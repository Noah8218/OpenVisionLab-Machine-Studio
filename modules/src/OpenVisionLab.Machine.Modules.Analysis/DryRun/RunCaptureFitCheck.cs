using System.Globalization;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Sequences;
using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.Machine.Vision.Generation;

using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.Machine.Modules.Analysis.DryRun;

/// <summary>
/// 역할: 실행 전에 격리 드라이런으로 촬영 스텝 시점의 제품 · 카메라 자리를 읽어, 제품이 시야에 다 들어오지 않으면 경고와 고칠 값을 만든다.
/// 흐름: TriggerCamera 스텝이 있는 시퀀스마다 실행과 같은 촬영 문맥으로 드라이런 → 시야 경계 거절은 그대로 경고, 장면 촬영은 엔진이 쓴 자리,
///       설정 오프셋 촬영은 BoundarySnapshot에서 카메라 X · 시야 · 제품 자리 계산 → 빗나가면 RunAlarmItemBuilder.FromCaptureMiss 항목을 경고로 바꿈.
/// 상태: 없음(static). 프로젝트를 읽기만 하고 시퀀스마다 격리 엔진을 돌린다(거절이 있으면 거절한 카메라 수만큼 더 돌린다).
/// 연관 클래스: DeterministicRecipeDryRunRunner(촬영 시점 자리), RunAlarmItemBuilder(고칠 값), CaptureFitCalculator(여유), UnitWorkpieceScenePoseResolver(유닛 제품 자리).
/// </summary>
public static class RunCaptureFitCheck
{
    public const string WarningCode = "Sequence.CaptureOutsideFovExpected";

    // 제품 자리 이름이 있는 경고(spec5 R5K1 · R5Q7 · R5ZC0). 이름마다 문구가 달라 코드를 나눈다(문구는 RunCheck.{코드} 카탈로그).
    public const string SensorSpotWarningCode = "Sequence.CaptureSpotOutsideFovSensor";
    public const string TableSpotWarningCode = "Sequence.CaptureSpotOutsideFovTable";
    public const string TableNameSpotWarningCode = "Sequence.CaptureSpotOutsideFovTableName";
    public const string JigSpotWarningCode = "Sequence.CaptureSpotOutsideFovJig";
    public const string JigAxisSpotWarningCode = "Sequence.CaptureSpotOutsideFovJigAxis";

    /// <summary>CheckAsync가 만든 항목인지(기존 문구와 제품 자리 이름이 있는 문구를 모두 포함).</summary>
    public static bool IsCaptureFitWarning(RunCheckItem item) =>
        item.Code is WarningCode or SensorSpotWarningCode or TableSpotWarningCode or TableNameSpotWarningCode or JigSpotWarningCode or JigAxisSpotWarningCode;

    /// <param name="readHeightReference">앱 실행과 같은 등록 높이 자산 읽기. null이면 높이 기준 카메라가 있는 시퀀스는 컴파일 거절로 점검하지 못한다.</param>
    public static async Task<IReadOnlyList<RunCheckItem>> CheckAsync(MachineProjectDocument project, CancellationToken cancellationToken = default,
        Func<string, int, byte[]>? readHeightReference = null, Func<string, ImageSetItemDefinition, GenerationRaster>? readGeneratedRaster = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var items = new List<RunCheckItem>();
        foreach (var capture in await ObserveCapturesAsync(project, readHeightReference, cancellationToken, readGeneratedRaster).ConfigureAwait(false))
            if (Check(project, capture) is { } item) items.Add(item);
        return items;
    }

    /// <summary>촬영 스텝마다 스텝 값이 받는 범위 힌트를 만든다. 알람 고칠 값과 같은 계산이고, 칸 아래 표시용이다(힌트 없음 = 목록에 없음).</summary>
    public static async Task<IReadOnlyList<RunStepValueHint>> HintsAsync(MachineProjectDocument project, CancellationToken cancellationToken = default,
        Func<string, int, byte[]>? readHeightReference = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var hints = new List<RunStepValueHint>();
        var claimed = new HashSet<(string SequenceId, string StepId)>();
        foreach (var capture in await ObserveCapturesAsync(project, readHeightReference, cancellationToken).ConfigureAwait(false))
        {
            var cause = RunCauseStepResolver.Resolve(project, capture.Sequence.Id, capture.Step.Id);
            if (cause is not { Kind: RunCauseKind.AxisMove or RunCauseKind.Timer }) continue;
            // 같은 원인 스텝은 이동 뒤 첫 촬영 기준이라 먼저 본 촬영만 쓴다.
            if (!claimed.Add((cause.SequenceId, cause.StepId))) continue;
            var causeStep = capture.Sequence.Steps.FirstOrDefault(item => item is not null && item.Id == cause.StepId);
            var camera = project.Devices.FirstOrDefault(device => device.Id == capture.Step.TargetId)?.Camera;
            if (causeStep is null || camera is null) continue;
            if (camera.CaptureSpotCount == 6) continue;

            double current = double.TryParse(causeStep.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : double.NaN;
            string? axisId = camera.Geometry is { } geometry ? geometry.AxisId : camera.NumericalInput?.AxisId;
            double offsetX = camera.Geometry?.OffsetX ?? camera.NumericalInput?.CameraOffsetX ?? 0;
            var product = capture.Nearest;
            CaptureFitRange? fit = null;
            string unit = "mm";
            if (cause.Kind == RunCauseKind.AxisMove)
            {
                if (cause.AxisId == axisId && RunCauseStepResolver.ResolveAxisBasis(project, cause.AxisId!) is { } basis)
                    fit = CaptureFitCalculator.AxisTargetAtPose(product, capture.Width, capture.Height, capture.Resolution, basis.Direction, basis.SoftLimitMin, basis.SoftLimitMax, current);
            }
            else if (string.IsNullOrEmpty(axisId) || !project.Axes.Any(axis => axis.Id == axisId))
            {
                unit = "s";
                var conveyor = project.Layouts.SelectMany(layout => layout.Components).Where(part => part.UnitId == capture.Sequence.UnitId && part.Kind == LayoutComponentKind.Conveyor)
                    .OrderBy(part => part.ZIndex).ThenBy(part => part.Id, StringComparer.Ordinal).FirstOrDefault();
                double speed = conveyor is null ? 0 : project.Devices.FirstOrDefault(device => device.Id == conveyor.BehaviorBindingId)?.Conveyor?.SpeedUnitsPerSecond ?? 0;
                if (speed > 0 && !double.IsNaN(current))
                    fit = CaptureFitCalculator.TransportSeconds(product.ProductX - speed * current, speed, product.ProductLength, capture.CameraPart.Transform.X, capture.Width, capture.Resolution, current);
            }

            // 범위 폭이 0.1 미만이면 값을 고를 여지가 없어 힌트를 내지 않는다.
            if (fit is not { } range || Math.Round(range.Max - range.Min, 9) < 0.1) continue;
            hints.Add(new RunStepValueHint(cause.SequenceId, cause.StepId, "Parameter", unit, range.Min, range.Max, Math.Round((range.Min + range.Max) / 2, 1),
                current >= range.Min && current <= range.Max, capture.Step.Id));
        }
        return hints;
    }

    // 드라이런 → 촬영 스텝 끝 스냅샷 → 카메라 X · 시야 · 가장 가까운 제품. Check와 Hints가 함께 쓴다.
    // 드라이런은 실제 실행과 같은 촬영 문맥(장면 기준 촬영 · 등록 높이 읽기)으로 돌린다. 시야 밖 촬영 거절은 기록하고 그 카메라만
    // 설정 오프셋 촬영으로 바꿔 뒤 촬영까지 이어 본다(DeterministicRecipeDryRunRunner continueAfterCaptureRejection). 실제 실행은 첫 거절에서 알람으로 멈춘다.
    private static async Task<List<CaptureView>> ObserveCapturesAsync(MachineProjectDocument project, Func<string, int, byte[]>? readHeightReference,
        CancellationToken cancellationToken, Func<string, ImageSetItemDefinition, GenerationRaster>? readGeneratedRaster = null)
    {
        var views = new List<CaptureView>();
        var components = project.Layouts.SelectMany(layout => layout.Components).OrderBy(component => component.ZIndex)
            .ThenBy(component => component.Id, StringComparer.Ordinal).ToArray();
        foreach (var sequence in project.Sequences.Where(item => item is not null && item.Steps.Any(step => step.Action == SequenceStepAction.TriggerCamera)))
        {
            var result = await new DeterministicRecipeDryRunRunner().RunAsync(project, sequence.Id, cancellationToken: cancellationToken,
                readHeightReference: readHeightReference, useSequenceCapture: true, continueAfterCaptureRejection: true,
                readGeneratedRaster: readGeneratedRaster).ConfigureAwait(false);
            if (result.Outcome == RecipeDryRunOutcome.Rejected) continue;
            var rejections = result.CaptureRejections.GroupBy(item => item.StepId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var trace in result.Timeline.Where(item => item.Action == SequenceStepAction.TriggerCamera))
            {
                // 반복 실행이어도 같은 촬영 스텝은 첫 촬영만 본다. 거절된 스텝은 거절한 촬영을 본다.
                if (!seen.Add(trace.StepId)) continue;
                var step = sequence.Steps.FirstOrDefault(item => item.Id == trace.StepId);
                if (step is null) continue;
                var view = rejections.TryGetValue(trace.StepId, out var rejection)
                    ? Observe(project, components, sequence, step, rejection.Trace, RejectedObservation(rejection)) is { } rejected ? rejected with { Rejected = true } : null
                    : Observe(project, components, sequence, step, trace, SceneObservation(trace, step));
                if (view is not null) views.Add(view);
            }
        }
        return views;
    }

    // 장면 기준 촬영이 받은 입력(엔진이 시야 경계를 판정한 카메라 · 제품 자리). 설정 오프셋 촬영이거나 제품 크기가 없으면 null이고, 그때는 점검이 장면에서 직접 계산한다.
    private static CaptureObservation? SceneObservation(RecipeDryRunStepTrace trace, SequenceStepDefinition step) =>
        trace.BoundarySnapshot.Cameras.FirstOrDefault(camera => camera.Id == step.TargetId)?.CaptureInput is
            { Mode: OpenVisionLab.Machine.Simulation.Camera.VirtualCameraCaptureMode.Scene, CameraX: { } x, CameraY: { } y, ProductLength: { } length, ProductWidth: { } width } input
            ? new CaptureObservation(x + input.RelativeX, y + input.RelativeY, length, width, x, y)
            : null;

    // 거절 원문(FieldOfViewBoundaryMessage)의 제품 · 카메라 자리. 실행 알람(RunAlarmItemBuilder)과 같은 값이다.
    private static CaptureObservation? RejectedObservation(RecipeDryRunCaptureRejection rejection) =>
        OpenVisionLab.Machine.Simulation.Camera.FieldOfViewBoundaryMessage.TryParse(rejection.Detail, out var values) ? RunAlarmItemBuilder.BoundaryObservation(values) : null;

    private sealed record CaptureView(SequenceDefinition Sequence, SequenceStepDefinition Step, RecipeDryRunStepTrace Trace, LayoutComponentDefinition CameraPart,
        double CameraX, double CameraY, double Width, double Height, int Resolution, CaptureObservation Nearest, CapturePlace? Place = null)
    {
        // 드라이런이 이 촬영을 시야 경계로 거절했다(실제 실행에서는 알람으로 멈추는 촬영).
        public bool Rejected { get; init; }
    }

    // 제품 자리 이름이 있는 경고 한 건. Arguments는 경고 문구의 {5}부터 들어간다. PartialOk면 제품이 시야에 일부라도 걸리면 경고하지 않는다(R5Q7).
    private sealed record CapturePlace(string Code, string[] Arguments, bool PartialOk = false);

    private static string Format(double value) => Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture);

    private static RunCheckItem? Check(MachineProjectDocument project, CaptureView view)
    {
        var (sequence, step, trace, cameraPart, cameraX, _, width, height, resolution, nearestView, place) = view;
        var nearest = (X: nearestView.ProductX, Y: nearestView.ProductY, Length: nearestView.ProductLength, Width: nearestView.ProductWidth);
        double half = (width - nearest.Length) / 2 - CaptureFitCalculator.Margin(width, resolution);
        double dx = nearest.X - cameraX, dy = nearest.Y - view.CameraY;
        // 드라이런이 거절한 촬영은 실행에서 알람으로 멈추므로 계산과 상관없이 경고한다(아래 R5Q7 일부 걸침 예외도 쓰지 않는다).
        if (!view.Rejected)
        {
            if (project.Devices.FirstOrDefault(device => device.Id == step.TargetId)?.Camera?.CaptureSpotCount == 6
                && Math.Abs(dx) < (width + nearest.Length) / 2 && Math.Abs(dy) < (height + nearest.Width) / 2) return null;
            if (Math.Abs(dx) <= half && Math.Abs(dy) <= (height - nearest.Width) / 2) return null;
            // R5Q7: 센서에서 멈춘 제품은 시야에 일부라도 걸리면 이 경고를 내지 않는다(전체가 안 들어오는 경우의 알림은 실행 중 알람이 맡는다).
            if (place is { PartialOk: true } && Math.Abs(dx) < (width + nearest.Length) / 2 && Math.Abs(dy) < (height + nearest.Width) / 2) return null;
        }

        var miss = RunAlarmItemBuilder.FromCaptureMiss(project, sequence.Id, step.Id, nearestView);
        string range = $"{Format(cameraX - width / 2)}~{Format(cameraX + width / 2)}";
        return miss with
        {
            Code = place?.Code ?? WarningCode,
            Severity = ProjectDocumentDiagnosticSeverity.Warning,
            Arguments = place is null ? [trace.Name, cameraPart.Name, Format(nearest.X), range, Format(nearest.Y),
                    $"{Format(view.CameraY - height / 2)}~{Format(view.CameraY + height / 2)}"]
                : place.Code == SensorSpotWarningCode
                    ? [trace.Name, cameraPart.Name, Format(nearest.X), Format(nearest.Y), range,
                        $"{Format(view.CameraY - height / 2)}~{Format(view.CameraY + height / 2)}"]
                    : [trace.Name, cameraPart.Name, Format(nearest.X), Format(nearest.Y), range, .. place.Arguments],
            Detail = miss.Detail + $" · dry-run tick {trace.StartedTick}" + (view.Rejected ? " · scene capture rejected" : "")
        };
    }

    // 제품 자리 이름(R5K1 · R5Q7). 고정 카메라이고 로봇이 옮기지 않는 유닛만 이름을 붙이고, 그 밖은 null(기존 경고 문구).
    private static CapturePlace? PlaceOf(MachineProjectDocument project, LayoutComponentDefinition[] unitParts, SequenceDefinition sequence, SequenceStepDefinition step)
    {
        int conveyors = unitParts.Count(part => part.Kind == LayoutComponentKind.Conveyor);
        var path = RunCauseStepResolver.PathTo(sequence, step.Id);
        if (conveyors == 1)
        {
            // R5Q7: 센서 대기 뒤 컨베이어 정지 스텝이 촬영 앞에 있을 때만(타이머 이송은 이름 없음, R5ZS6).
            var conveyor = unitParts.First(part => part.Kind == LayoutComponentKind.Conveyor);
            string? runChannel = project.Devices.FirstOrDefault(device => device.Id == conveyor.BehaviorBindingId)?.Conveyor?.RunCommandChannelId;
            if (path is null || string.IsNullOrEmpty(runChannel) || RunCauseStepResolver.Resolve(project, sequence.Id, step.Id) is not { Kind: RunCauseKind.Sensor } cause) return null;
            int causeIndex = path.ToList().FindIndex(item => item.Id == cause.StepId);
            bool stops = causeIndex >= 0 && path.Skip(causeIndex + 1).Take(path.Count - causeIndex - 2)
                .Any(item => item.Action == SequenceStepAction.SetSignal && item.TargetId == runChannel && IsOff(item.Parameter));
            return stops ? new CapturePlace(SensorSpotWarningCode, [], PartialOk: true) : null;
        }
        if (conveyors > 0 || unitParts.Any(part => part.Kind == LayoutComponentKind.Robot)) return null;

        var stage = unitParts.FirstOrDefault(part => part.Kind == LayoutComponentKind.RotaryStage && project.Devices.Any(device => device.IndexTable?.RotaryStageComponentId == part.Id));
        if (stage is null) return null;
        string name = stage.Name is { Length: > 0 } stageName ? stageName : stage.Id;
        string? indexChannel = project.Devices.FirstOrDefault(device => device.IndexTable?.RotaryStageComponentId == stage.Id)?.IndexTable?.IndexCommandChannelId;
        if (path is null || string.IsNullOrEmpty(indexChannel)) return new CapturePlace(TableNameSpotWarningCode, [name]);
        // k = 촬영 스텝 앞 최단 경로의 [테이블 회전 명령 켜기] 스텝 수. shortcut: 분기 뒤 경로는 따르지 않음(최단 경로 하나만 센다).
        int turns = path.Take(path.Count - 1).Count(item => item.Action == SequenceStepAction.SetSignal && item.TargetId == indexChannel && !IsOff(item.Parameter));
        return new CapturePlace(TableSpotWarningCode, [name, turns.ToString(CultureInfo.InvariantCulture)]);
    }

    private static bool IsOff(string parameter) => parameter.Trim().ToLowerInvariant() is "false" or "0";

    // 드라이런에 제품이 없는 고정 지그 유닛의 제품 자리(R5K1 · R5ZC0). 엔진은 이 제품을 모르므로 정적으로 구한다.
    // 바닥 지그 = FixedProductX/Y ?? 기계 프레임 ?? 유닛 기준 원점(UnitSequenceGenerator.FixedProductSpot과 같은 식), 축 지그 = 촬영 시점 축 위치의 이송대 + 지그 X · Y 오프셋.
    // shortcut: 로봇이 옮긴 고정 지그 제품(R5R2)은 따라가지 않아 로봇 · 컨베이어 · 테이블 유닛은 제품을 만들지 않는다.
    private static (double X, double Y, CapturePlace Place)? StaticJigSpot(MachineProjectDocument project, LayoutComponentDefinition[] components, LayoutComponentDefinition[] unitParts,
        string? unitId, Func<string, double?> axisPositions)
    {
        var unit = unitId is null ? null : project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item is not null && item.Id == unitId);
        if (unit is not { FixedJigEnabled: true }
            || unitParts.Any(part => part.Kind is LayoutComponentKind.Conveyor or LayoutComponentKind.Robot
                || part.Kind == LayoutComponentKind.RotaryStage && project.Devices.Any(device => device.IndexTable?.RotaryStageComponentId == part.Id))) return null;

        if (unit.FixedJigAxisId is { Length: > 0 } axisId && project.Axes.FirstOrDefault(item => item.Id == axisId) is { } axis
            && unitParts.FirstOrDefault(part => part.Kind == LayoutComponentKind.LinearStage && part.BehaviorBindingId == axisId) is { } stage)
        {
            // 축 위치는 드라이런 촬영 시점 값이라 앞선 이동 스텝이 이미 반영돼 있다(없으면 축 원점).
            var carriage = LayoutMountResolver.ResolveWorldPosition(components, axisPositions, stage.Id);
            string axisName = axis.Name is { Length: > 0 } name ? name : axisId;
            return (carriage.X + (unit.FixedProductX ?? 0), carriage.Y + (unit.FixedProductY ?? 0),
                new CapturePlace(JigAxisSpotWarningCode, [axisName, Format(axisPositions(axisId) ?? 0)]));
        }

        var frame = unitParts.FirstOrDefault(part => part.Kind == LayoutComponentKind.MachineFrame);
        return (unit.FixedProductX ?? frame?.Transform.X ?? unit.BaseOrigin?.X ?? 0, unit.FixedProductY ?? frame?.Transform.Y ?? unit.BaseOrigin?.Y ?? 0, new CapturePlace(JigSpotWarningCode, []));
    }

    // engine이 있으면(장면 기준 촬영의 입력 또는 거절 원문) 그 카메라 · 제품 자리를 쓰고, 없으면 스냅샷에서 직접 계산한다. 자리 이름(place)은 둘 다 같은 규칙으로 붙인다.
    private static CaptureView? Observe(MachineProjectDocument project, LayoutComponentDefinition[] components, SequenceDefinition sequence,
        SequenceStepDefinition step, RecipeDryRunStepTrace trace, CaptureObservation? engine = null)
    {
        var snapshot = trace.BoundarySnapshot;
        var camera = project.Devices.FirstOrDefault(device => device.Id == step.TargetId && device.Kind == Core.Devices.DeviceKind.Camera)?.Camera;
        var cameraPart = components.FirstOrDefault(component => component.Kind == LayoutComponentKind.Camera && component.BehaviorBindingId == step.TargetId);
        if (camera is null || cameraPart is null) return null;

        // CameraCaptureInputResolver와 같은 공용 해석(LayoutMountResolver)을 쓴다.
        double partX = snapshot.LayoutComponents.FirstOrDefault(component => component.Id == cameraPart.Id)?.X ?? cameraPart.Transform.X;
        var axisPositions = LayoutMountResolver.AxisPositions(project.Axes, snapshot.Axes);
        var (cameraX, cameraY) = LayoutMountResolver.ResolveCameraPosition(components, axisPositions, cameraPart, camera, partX);
        double width = camera.Geometry?.FieldOfViewWidth ?? camera.NumericalInput?.FieldOfView ?? 120;
        double height = camera.Geometry?.FieldOfViewHeight ?? camera.NumericalInput?.FieldOfViewHeight ?? width;
        int resolution = camera.Geometry?.ResolutionWidth ?? camera.NumericalInput?.ResolutionWidth ?? 0;

        var products = new List<(double X, double Y, double Length, double Width)>();
        foreach (var product in snapshot.LayoutComponents.Where(component => component.Kind == LayoutComponentKind.Workpiece
            && component.IsWorkpiecePresent == true && component.WorkpieceInstanceId is not null
            && (sequence.UnitId is null || components.FirstOrDefault(part => part.Id == component.Id)?.UnitId == sequence.UnitId)))
            products.Add((product.X, product.Y, product.Width, product.Height));
        var authoredGeometry = UnitWorkpieceScenePoseResolver.CreateGeometry(components, snapshot.LayoutComponents);
        var frames = UnitWorkpieceScenePoseResolver.CreateReferenceFrames(project.Stations.SelectMany(station => station.Units), authoredGeometry);
        var sceneGeometry = UnitWorkpieceScenePoseResolver.CreateGeometry(frames.Concat(components), snapshot.LayoutComponents);
        foreach (var (slot, product) in UnitWorkpieceScenePoseResolver.Resolve(sceneGeometry, snapshot.UnitMaterialSlots))
            if (sequence.UnitId is null || slot.UnitId == sequence.UnitId)
                products.Add((product.Transform.X, product.Transform.Y, UnitCarrierAnchorRuntimeConfiguration.PieceLength, UnitCarrierAnchorRuntimeConfiguration.PieceWidth));

        // 라인스캔 카메라는 제품 자리 이름 없이 기존 규칙을 따른다(spec5 R5Q7). 이름은 고정 카메라(축 · 부품 장착 아님)에만 붙인다.
        string? cameraAxisId = camera.Geometry is { } geometry ? geometry.AxisId : camera.NumericalInput?.AxisId;
        bool lineScan = camera.ScanLength is > 0;
        bool fixedMount = cameraPart.MountedOnComponentId is null && (string.IsNullOrEmpty(cameraAxisId) || project.Axes.All(axis => axis.Id != cameraAxisId));
        bool fixedCamera = !lineScan && fixedMount;
        var unitParts = sequence.UnitId is null ? [] : components.Where(part => part.UnitId == sequence.UnitId).ToArray();
        CapturePlace? place = null;
        if (products.Count == 0)
        {
            if ((lineScan ? null : StaticJigSpot(project, components, unitParts, sequence.UnitId, axisPositions)) is { } jig)
            {
                products.Add((jig.X, jig.Y, UnitCarrierAnchorRuntimeConfiguration.PieceLength, UnitCarrierAnchorRuntimeConfiguration.PieceWidth));
                place = jig.Place;
            }
            else if (engine is null) return null;
        }
        else if (fixedCamera) place = PlaceOf(project, unitParts, sequence, step);

        if (engine is { CameraX: { } engineX, CameraY: { } engineY })
            return new CaptureView(sequence, step, trace, cameraPart, engineX, engineY, width, height, resolution, engine, place);

        // 장면 입력 없이 찍힌 고정 카메라(축 · 부품 장착 아님)는 Y를 비교하지 않는다. 실행은 이 촬영을 설정 오프셋으로 합성해
        // 제품을 시야 가운데에서 Y로 OffsetY + CenterY만큼 떨어진 자리에 두고(NumericalCameraInput), 배치의 제품 Y는 쓰지 않는다.
        // CenterY(기하가 없으면 LayoutMountResolver 기본값 0)를 배치 Y로 보고 비교하면 실행과 반대가 된다: 예제 19 · 21 · 22 · 23 · 31 · 45
        // (CenterY 0 대 제품 Y 230 · 340 · 180)는 경고했지만 실행은 끝까지 가고, CenterY를 230으로 맞춘 21은 그 비교를 통과하지만
        // 실행은 촬영에서 멈춘다(이 경우는 이 점검도 잡지 못한다). 그래서 제품은 X로만 고르고 시야 가운데 Y는 그 제품 Y로 둔다.
        // X(이송 방향 · 센서 정지 자리) 경고는 그대로다.
        bool compareY = !fixedMount;
        var nearest = products.OrderBy(product => Math.Pow(product.X - cameraX, 2) + (compareY ? Math.Pow(product.Y - cameraY, 2) : 0)).First();
        if (!compareY) cameraY = nearest.Y;
        return new CaptureView(sequence, step, trace, cameraPart, cameraX, cameraY, width, height, resolution,
            new CaptureObservation(nearest.X, nearest.Y, nearest.Length, nearest.Width, cameraX, cameraY), place);
    }
}

