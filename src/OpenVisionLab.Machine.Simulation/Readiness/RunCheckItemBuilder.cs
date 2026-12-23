using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Simulation.Readiness;

/// <summary>
/// 역할: 컴파일 오류와 컴파일러가 보지 않는 추가 점검을 RunCheckItem 목록으로 바꾼다.
/// 흐름: 컴파일 오류별 항목 → 추가 점검 항목 → 같은 Key 제거 → 심각도(Error, Warning, Information) 순 정렬(같은 심각도는 만든 순서).
/// 상태: 없음(static). 프로젝트를 바꾸지 않고, 한 번 부른 안에서만 유닛별 생성기 결과를 캐시한다.
/// 연관 클래스: MachineProjectRuntimeCompilationResult(입력), UnitSequenceGenerator(고칠 값 · 추가 점검), RunCheckItem(결과).
/// </summary>
public static partial class RunCheckItemBuilder
{
    private const int DefaultWaitTimeoutMs = 10000;
    private const int SimulationTimeoutLimitMs = 120000;
    private const double NgPlaceBoxHalfDepth = 32;

    /// <summary>R485 · R486 공통 짝 찾기: 점(x, y)에 가장 가까운 NG 출구 중 X 차 ≤ 배출 영역/2 · Y 차 ≤ 100 mm인 것, 없으면 null.
    /// shortcut: NG 놓기 뒤 배출 스텝의 출구는 보지 않는다, 스텝까지 보려면 시퀀스를 따라가야 한다.</summary>
    public static LayoutComponentDefinition? FindNgPairExit(IEnumerable<LayoutComponentDefinition> components, double x, double y) =>
        components
            .Where(component => component.Kind == LayoutComponentKind.ExitPosition && component.MaterialRoute == "NG"
                && Math.Abs(component.Transform.X - x) <= component.Size.Width / 2 && Math.Abs(component.Transform.Y - y) <= 100)
            .OrderBy(component => Math.Abs(component.Transform.X - x) + Math.Abs(component.Transform.Y - y))
            .FirstOrDefault();

    /// <param name="cameraInspectionSlot">R5ZN1: 회전 테이블 카메라 → (첫 배출 칸 번호, 옮길 빈 칸 번호 또는 null), 칸 규칙은 Studio(IndexTableCameraSlots)에만 있어 값을 받아 쓴다. null이면 R5ZN1 문구 · 단추 없이 기존 항목만 낸다.</param>
    public static IReadOnlyList<RunCheckItem> Build(MachineProjectDocument project, MachineProjectRuntimeCompilationResult compilation,
        Func<LayoutComponentDefinition, (int ExitSlot, int? TargetSlot)?>? cameraInspectionSlot = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(compilation);
        return BuildItems(project, compilation.Errors, cameraInspectionSlot);
    }

    /// <summary>컴파일이 이미 성공했을 때 부른다(컴파일 오류 없이 추가 점검 항목만 낸다).</summary>
    public static IReadOnlyList<RunCheckItem> Build(MachineProjectDocument project, Func<LayoutComponentDefinition, (int ExitSlot, int? TargetSlot)?>? cameraInspectionSlot = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        return BuildItems(project, [], cameraInspectionSlot);
    }

    public static bool IsUnusedExit(MachineProjectDocument project, LayoutComponentDefinition exit) => new Scope(project).IsUnusedExit(exit);

    /// <summary>
    /// 점검 · 알람 문구 인자에 넣을 스텝 이름. 이름이 비면 스텝 ID 대신 화면 번호 "#NN"(그 시퀀스 안 1부터, 두 자리 — Studio ScreenNames.Step과 같은 번호)을 쓴다.
    /// 스텝 ID는 화면 글에 쓰지 않는다(사용자 지시 2026-12-03). 스텝 ID는 항목 대상(RunCheckTarget.Id)에 그대로 남는다.
    /// 시퀀스에서 스텝을 찾지 못하면 번호 없는 "#"이다(호출한 쪽은 늘 그 시퀀스의 스텝을 넘긴다).
    /// </summary>
    internal static string StepText(SequenceDefinition? sequence, SequenceStepDefinition step)
    {
        if (!string.IsNullOrWhiteSpace(step.Name) && step.Name != step.Id) return step.Name;
        int index = sequence?.Steps.FindIndex(item => item is not null && item.Id == step.Id) ?? -1;
        return index < 0 ? "#" : "#" + (index + 1).ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 역할 실습 R2(로봇 두 대, 2026-12-06) 결함 2: 고정 지그 제품은 유닛의 고정 지그 로봇(자동 생성이 고른 로봇, 런타임 고정 지그 자리와 같은 판정) 하나만 집는다.
    /// gripChannelId가 같은 유닛의 다른 로봇의 집기 확인(진공 · 그립) 채널이면 (그 로봇, 고정 지그 로봇)을, 아니면 null을 준다. 실행 전 점검과 알람 원인 줄이 함께 쓴다.
    /// </summary>
    public static (LayoutComponentDefinition Robot, LayoutComponentDefinition JigRobot)? OtherRobotOnFixedJig(MachineProjectDocument project, string? unitId, string? gripChannelId)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (string.IsNullOrEmpty(unitId) || string.IsNullOrEmpty(gripChannelId)
            || project.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == unitId) is not { FixedJigEnabled: true }
            || project.Devices.FirstOrDefault(device => device?.Robot is { } robot && robot.GrippedChannelId == gripChannelId) is not { } robotDevice
            || UnitSequenceGenerator.FindGeneratedFixedJigRobot(project, unitId)?.Robot is not { } jigRobot
            || jigRobot.BehaviorBindingId == robotDevice.Id) return null;
        var layout = project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
        var robotPart = layout?.Components.FirstOrDefault(part => part.Kind == LayoutComponentKind.Robot && part.BehaviorBindingId == robotDevice.Id && part.UnitId == unitId);
        return robotPart is null ? null : (robotPart, jigRobot);
    }

    /// <summary>준비 점검 Unit.NoNgPath(NG로 갈 길이 없는 컨베이어 유닛)에 해당하면 NG 제품이 나갈 출구, 아니면 null. 시퀀스 생성 알림도 같은 조건을 쓴다.</summary>
    public static LayoutComponentDefinition? NoNgPathOkExit(MachineProjectDocument project, string unitId) => new Scope(project).NoNgPathOkExit(unitId);

    public static bool IsScanMountSettingsTarget(MachineProjectDocument project, LayoutComponentDefinition camera) =>
        camera.Kind == LayoutComponentKind.Camera && camera.BehaviorBindingId is { } cameraId
        && ReferenceEquals(ScanConveyorRule.ScanCameraPart(project, cameraId), camera)
        && MachineProjectRuntimeCameraCompiler.ResolveScanConveyor(project, cameraId).Problem == ScanConveyorProblem.NoConveyorUnderView;

    private static IReadOnlyList<RunCheckItem> BuildItems(MachineProjectDocument project, IReadOnlyList<MachineProjectRuntimeCompilationError> errors,
        Func<LayoutComponentDefinition, (int ExitSlot, int? TargetSlot)?>? cameraInspectionSlot)
    {
        var scope = new Scope(project, errors.Any(error => error.Code == MachineProjectRuntimeCompilationErrorCode.LayoutValidationFailed), cameraInspectionSlot);
        var items = new List<RunCheckItem>();
        items.AddRange(errors.Select(scope.FromCompilationError));
        scope.AddExtraChecks(items);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        return items.Where(item => keys.Add(item.Key)).OrderByDescending(item => item.Severity).ToList();
    }

    private sealed class Scope
    {
        private readonly MachineProjectDocument _project;
        private readonly List<LayoutComponentDefinition> _allParts;
        private readonly List<LayoutComponentDefinition> _activeParts;
        private readonly List<SequenceDefinition> _sequences;
        private readonly Dictionary<string, MachineUnitDefinition> _units;
        private readonly Dictionary<string, UnitSequenceGenerationResult?> _generated = new(StringComparer.Ordinal);
        private readonly bool _layoutInvalid;
        private readonly Func<LayoutComponentDefinition, (int ExitSlot, int? TargetSlot)?>? _cameraInspectionSlot;

        public Scope(MachineProjectDocument project, bool layoutInvalid = false, Func<LayoutComponentDefinition, (int ExitSlot, int? TargetSlot)?>? cameraInspectionSlot = null)
        {
            _project = project;
            _layoutInvalid = layoutInvalid;
            _cameraInspectionSlot = cameraInspectionSlot;
            _allParts = project.Layouts.SelectMany(layout => layout.Components).ToList();
            var active = project.Layouts.FirstOrDefault(layout => layout.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
            _activeParts = active?.Components.ToList() ?? [];
            _sequences = project.Sequences.Where(sequence => sequence is not null).ToList();
            _units = new Dictionary<string, MachineUnitDefinition>(StringComparer.Ordinal);
            foreach (var unit in project.Stations.SelectMany(station => station.Units)) _units.TryAdd(unit.Id, unit);
        }

        public RunCheckItem FromCompilationError(MachineProjectRuntimeCompilationError error)
        {
            string detail = $"{error.Code}({error.TargetId ?? "project"}): {error.Message}";
            return error.Code switch
            {
                MachineProjectRuntimeCompilationErrorCode.LayoutValidationFailed => FromLayoutError(error, detail),
                MachineProjectRuntimeCompilationErrorCode.SequenceCompilationFailed => FromSequenceError(error, detail),
                _ => FromOtherError(error, detail)
            };
        }

        // shortcut: 내부 코드를 메시지 접두에서 읽는다(만드는 곳 MachineProjectRuntimeLayoutCompiler 한 곳), 오류에 내부 코드 필드가 생기면 그 필드로 바꾼다.
        private RunCheckItem FromLayoutError(MachineProjectRuntimeCompilationError error, string detail)
        {
            bool known = TryReadInnerCode(error.Message, out MachineProjectLayoutValidationErrorCode inner);
            string code = known ? $"Layout.{inner}" : "Runtime.LayoutValidationFailed";
            var part = error.TargetId is null ? null : FindPart(error.TargetId);
            if (part is null) return Item(code, [], new RunCheckTarget(RunCheckTargetKind.Project, error.TargetId), [], detail);
            if (inner == MachineProjectLayoutValidationErrorCode.UnsupportedBehaviorBinding && IsExitRouteMissing(part))
                return ExitRouteCheck(part, detail);

            var target = ComponentTarget(part.Id);
            var fixes = new List<RunCheckFix>();
            if (known && inner is MachineProjectLayoutValidationErrorCode.WorkpieceConveyorComponentRequired or MachineProjectLayoutValidationErrorCode.WorkpieceConveyorComponentNotFound
                    or MachineProjectLayoutValidationErrorCode.WorkpieceCarrierMustBeConveyor
                && part.Kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition && part.UnitId is not null)
            {
                var conveyors = _allParts.Where(item => item.Kind == LayoutComponentKind.Conveyor && item.UnitId == part.UnitId).Take(2).ToList();
                if (conveyors.Count == 1)
                    fixes.Add(SetValue("ConnectToConveyor", new RunCheckTarget(RunCheckTargetKind.Component, part.Id, null, "MaterialConveyorId"), conveyors[0].Id, [conveyors[0].Name]));
            }

            fixes.Add(GoTo("GoToComponent", target));
            return Item(code, [part.Name], target, fixes, detail);
        }

        // shortcut: 내부 코드를 메시지 접두에서 읽는다(만드는 곳 MachineProjectRuntimeSequenceCompiler), 오류에 내부 코드 필드가 생기면 그 필드로 바꾼다.
        private RunCheckItem FromSequenceError(MachineProjectRuntimeCompilationError error, string detail)
        {
            bool known = TryReadInnerCode(error.Message, out SequenceCompilationErrorCode inner);
            string code = known ? $"Sequence.{inner}" : "Runtime.SequenceCompilationFailed";
            string? targetId = error.TargetId;
            List<SequenceDefinition> owners = targetId is null ? [] : _sequences.Where(sequence => sequence.Steps.Any(step => step is not null && step.Id == targetId)).ToList();
            var ownerSequence = owners.Count == 1 ? owners[0] : null;
            var step = ownerSequence?.Steps.First(item => item is not null && item.Id == targetId);
            if (step is null)
            {
                var sequence = targetId is null ? null : _sequences.FirstOrDefault(item => item.Id == targetId);
                if (sequence is null) return Item(code, [], new RunCheckTarget(RunCheckTargetKind.Project, targetId), [], detail);

                var unitTarget = UnitTarget(sequence);
                // R5G3: 스텝도 장치도 없는 유닛은 장치가 없다고 말한다. [수정 위치로](장비 배치 1단계)는 Studio 이동이 필요해 아직 단추가 없다.
                if (known && inner == SequenceCompilationErrorCode.NoSteps && sequence.UnitId is not null && _units.TryGetValue(sequence.UnitId, out var emptyUnit)
                    && !_allParts.Any(part => part.UnitId == sequence.UnitId))
                    return Item("Unit.NoDevices", [UnitName(emptyUnit)], unitTarget, [GoTo("GoToLineShape", unitTarget)], detail);
                var unitFixes = new List<RunCheckFix>();
                if (known && inner == SequenceCompilationErrorCode.NoSteps && sequence.UnitId is not null && Generated(sequence.UnitId) is { Steps.Count: > 0 })
                    unitFixes.Add(new RunCheckFix(RunCheckFixKind.RegenerateSequence, "GenerateSequence", [], unitTarget));
                unitFixes.Add(GoTo("GoToSequence", unitTarget));
                return Item(code, [], unitTarget, unitFixes, detail);
            }

            var target = new RunCheckTarget(RunCheckTargetKind.Step, step.Id, ownerSequence!.Id, known ? FieldOf(inner) : null);
            var fixes = new List<RunCheckFix>();
            string stepName = StepName(ownerSequence, step);
            if (known && inner == SequenceCompilationErrorCode.InvalidTimeout)
            {
                string fixedValue = Format(TimeoutFix(step));
                fixes.Add(SetValue("SetTimeout", target, fixedValue, [stepName, Seconds(step.TimeoutMs), Seconds(TimeoutFix(step))]));
            }
            else if (known && inner is SequenceCompilationErrorCode.TargetIdRequired or SequenceCompilationErrorCode.UnknownAxis
                         or SequenceCompilationErrorCode.UnknownCamera or SequenceCompilationErrorCode.UnexpectedTargetId)
            {
                var candidates = TargetCandidates(ownerSequence.UnitId, step);
                if (candidates.Count > 0)
                    fixes.Add(SetValue("AssignTarget", new RunCheckTarget(RunCheckTargetKind.Step, step.Id, ownerSequence.Id, "TargetId"),
                        candidates[0].BehaviorBindingId!, candidates.Select(part => part.Name).ToList()));
            }

            fixes.Add(GoTo("GoToStep", target));
            return Item(code, [stepName], target, fixes, detail);
        }

        private RunCheckItem FromOtherError(MachineProjectRuntimeCompilationError error, string detail)
        {
            string code = $"Runtime.{error.Code}";
            string? targetId = error.TargetId;
            if (error.Code is MachineProjectRuntimeCompilationErrorCode.AutomaticSequenceIdRequired or MachineProjectRuntimeCompilationErrorCode.AutomaticSequenceNotFound)
            {
                var automatic = new RunCheckTarget(RunCheckTargetKind.Project, null, Field: "AutomaticRun");
                return Item("NoAutomaticRun", [], automatic, [GoTo("GoToSequence", automatic)], detail);
            }
            if (targetId is null) return Item(code, [], new RunCheckTarget(RunCheckTargetKind.Project, null), [], detail);
            if (error.Code == MachineProjectRuntimeCompilationErrorCode.RuntimeConfigurationInvalid
                && FindPart(targetId) is { } exit && IsExitRouteMissing(exit))
                return ExitRouteCheck(exit, detail);

            if (error.Code == MachineProjectRuntimeCompilationErrorCode.CameraDecisionInvalid
                && error.Message.Contains(MachineProjectRuntimeCameraCompiler.AxisScanSpeedLimitMarker, StringComparison.Ordinal)
                && _project.Devices.FirstOrDefault(device => device.Id == targetId) is { Camera: { } scanCamera } scanDevice
                && MachineProjectRuntimeCameraCompiler.ResolveScanConveyor(_project, targetId).ScanAxisId is { } scanAxisId
                && _project.Axes.FirstOrDefault(axis => axis.Id == scanAxisId) is { } scanAxis)
            {
                var scanPart = _activeParts.FirstOrDefault(part => part.BehaviorBindingId == targetId);
                var axisPart = _activeParts.FirstOrDefault(part => part.BehaviorBindingId == scanAxisId);
                var scanTarget = scanPart is null ? new RunCheckTarget(RunCheckTargetKind.Project, targetId) : ComponentTarget(scanPart.Id);
                return Item("Camera.ScanAxisSpeedLimit", [scanPart?.Name ?? scanDevice.Name, axisPart?.Name ?? scanAxis.Name,
                    Format(scanCamera.ScanSpeed ?? scanAxis.MaxVelocity), Format(scanAxis.MaxVelocity)], scanTarget,
                    scanPart is null ? [] : [GoTo("GoToComponent", scanTarget)], detail);
            }

            if (targetId.StartsWith("simulation.", StringComparison.Ordinal) || targetId.StartsWith("materialFlow.", StringComparison.Ordinal)
                || targetId.StartsWith("materialPositions", StringComparison.Ordinal))
            {
                var setting = new RunCheckTarget(RunCheckTargetKind.Setting, targetId);
                return Item(code, [], setting, [new RunCheckFix(RunCheckFixKind.OpenSettings, "OpenSimulationSettings", [], setting)], detail);
            }

            var part = FindPart(targetId)
                ?? _allParts.Where(item => item.BehaviorBindingId == targetId).OrderBy(item => item.ZIndex).ThenBy(item => item.Id, StringComparer.Ordinal).FirstOrDefault();
            if (part is not null)
            {
                var target = ComponentTarget(part.Id);
                return Item(code, [part.Name], target, [GoTo("GoToComponent", target)], detail);
            }

            var sequence = _sequences.FirstOrDefault(item => item.Id == targetId);
            if (sequence is not null)
            {
                var target = UnitTarget(sequence);
                return Item(code, [], target, [GoTo("GoToSequence", target)], detail);
            }

            return Item(code, [], new RunCheckTarget(RunCheckTargetKind.Project, targetId), [], detail);
        }

        private static bool TryReadInnerCode<T>(string message, out T code) where T : struct, Enum
        {
            code = default;
            int end = message.IndexOf(": ", StringComparison.Ordinal);
            return end > 0 && Enum.TryParse(message[..end], out code) && Enum.IsDefined(code);
        }

        private static string? FieldOf(SequenceCompilationErrorCode code) => code switch
        {
            SequenceCompilationErrorCode.InvalidTimeout => "TimeoutMs",
            SequenceCompilationErrorCode.TargetIdRequired or SequenceCompilationErrorCode.UnexpectedTargetId or SequenceCompilationErrorCode.UnknownSignal
                or SequenceCompilationErrorCode.InvalidSignalKind or SequenceCompilationErrorCode.UnknownAxis or SequenceCompilationErrorCode.UnknownCamera
                or SequenceCompilationErrorCode.UnknownSubsequence => "TargetId",
            SequenceCompilationErrorCode.InvalidBooleanParameter or SequenceCompilationErrorCode.InvalidNumericParameter
                or SequenceCompilationErrorCode.UnexpectedParameter or SequenceCompilationErrorCode.RecipeIdRequired => "Parameter",
            SequenceCompilationErrorCode.NextStepNotFound or SequenceCompilationErrorCode.MissingSuccessor
                or SequenceCompilationErrorCode.CompleteStepHasTransition => "NextStepId",
            SequenceCompilationErrorCode.ErrorStepNotFound => "ErrorStepId",
            SequenceCompilationErrorCode.FailureStepRequired or SequenceCompilationErrorCode.FailureStepNotFound
                or SequenceCompilationErrorCode.FailureStepNotAllowed => "FailureStepId",
            SequenceCompilationErrorCode.WorkpieceComponentIdRequired or SequenceCompilationErrorCode.UnexpectedWorkpieceComponentId
                or SequenceCompilationErrorCode.UnknownWorkpieceComponent => "WorkpieceComponentId",
            SequenceCompilationErrorCode.ExpectedTargetIdRequired => "ExpectedTargetId",
            SequenceCompilationErrorCode.ExpectedStateRequired => "ExpectedState",
            _ => null
        };

        // SequenceCompiler 분기 기준: WaitVisionResult만 양수 필수, 대기 스텝은 0 이상, 그 밖(BranchInspection 포함)은 0이어야 한다.
        private static int TimeoutFix(SequenceStepDefinition step) => step.Action switch
        {
            SequenceStepAction.WaitVisionResult => UnitSequenceGenerator.InspectionTimeoutMs,
            SequenceStepAction.WaitSignal or SequenceStepAction.Wait or SequenceStepAction.WaitAxisDone or SequenceStepAction.FeedUnitWorkpiece
                or SequenceStepAction.ReceiveUnitWorkpiece or SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.EjectUnitWorkpiece => DefaultWaitTimeoutMs,
            SequenceStepAction.MoveAxis when step.WaitForAxisCompletion => DefaultWaitTimeoutMs,
            _ => 0
        };

        private List<LayoutComponentDefinition> TargetCandidates(string? unitId, SequenceStepDefinition step)
        {
            LayoutComponentKind[] kinds = step.Action switch
            {
                SequenceStepAction.MoveAxis or SequenceStepAction.WaitAxisDone => [LayoutComponentKind.LinearStage, LayoutComponentKind.RotaryStage],
                SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult => [LayoutComponentKind.Camera],
                _ => []
            };
            if (unitId is null || kinds.Length == 0) return [];
            return _activeParts
                .Where(part => part.UnitId == unitId && kinds.Contains(part.Kind) && !string.IsNullOrEmpty(part.BehaviorBindingId) && part.BehaviorBindingId != step.TargetId)
                .OrderBy(part => part.ZIndex).ThenBy(part => part.Id, StringComparer.Ordinal)
                .GroupBy(part => part.BehaviorBindingId, StringComparer.Ordinal).Select(group => group.First()).ToList();
        }

        // 0-e: 공통 점검은 순서 값이 붙은 목록이다. 등록된 점검(내장 로봇 점검 · 모듈)은 순서 값 자리에 끼워 같은 목록으로 부른다.
        // 항목 순서가 결과 순서(같은 심각도 안)를 정하므로 순서 값은 0-e 이전 호출 순서를 그대로 옮긴 것이다.
        public void AddExtraChecks(List<RunCheckItem> items)
        {
            var context = new RunCheckContext(_project) { Scope = this };
            var core = new (int Order, Action<List<RunCheckItem>> Add)[]
            {
                (100, AddStepChecks),
                (200, AddUnitWithoutSequenceChecks),
                (300, AddNothingToRunCheck),
                (400, AddSensorZoneChecks),
                (500, AddCameraRecipeChecks),
                (600, AddExternalInspectionPerRequestChecks),
                (700, AddScanConveyorChecks),
                (800, AddHardwareTriggerChecks),
                (1100, AddFeedConnectionChecks),
                (1200, AddMissingFeedChecks),
                (1300, AddUnitChainChecks),
                (1500, AddExitPositionChecks),
                (1600, AddExitRouteChecks),
                (1620, AddSequenceFlowChecks),
                (1650, AddSensorFlowChecks),
                (1700, AddUnusedExitChecks),
                (1800, AddSharedNgPusherChecks),
                (1900, AddMissingBranchChecks),
                (2000, AddNoNgPathChecks),
                (2100, AddGeneratedUnitChecks),
            };
            var registered = RunCheckSources.All.Select(source => (source.Order, Add: (Action<List<RunCheckItem>>)(list => source.AddChecks(context, list))));
            foreach (var (_, add) in core.Concat(registered).OrderBy(entry => entry.Order)) add(items);
        }

        private void AddStepChecks(List<RunCheckItem> items)
        {
            foreach (var sequence in _sequences)
            {
                foreach (var step in sequence.Steps.Where(step => step is not null))
                {
                    AddAxisRangeCheck(items, sequence, step);
                    AddTimeoutRangeCheck(items, sequence, step);
                    AddServoOffCheck(items, sequence, step);
                }
            }
        }

        private void AddExitRouteChecks(List<RunCheckItem> items)
        {
            if (_project.MaterialFlow.Enabled)
                foreach (var exit in _activeParts.Where(IsExitRouteMissing))
                    items.Add(ExitRouteCheck(exit, "Exit position has no route policy."));
        }

        private void AddGeneratedUnitChecks(List<RunCheckItem> items)
        {
            var checkedUnits = new HashSet<string>(StringComparer.Ordinal);
            var generatedUnits = _sequences.Where(sequence => !string.IsNullOrEmpty(sequence.UnitId) && checkedUnits.Add(sequence.UnitId!))
                .Select(sequence => (Sequence: sequence, Generation: Generated(sequence.UnitId!))).Where(item => item.Generation is not null).ToList();
            foreach (var (sequence, generation) in generatedUnits) AddComponentNotInSequenceChecks(items, sequence, generation!);
            foreach (var (sequence, generation) in generatedUnits) AddUnusedComponentChecks(items, sequence, generation!);
        }

        private static bool IsExitRouteMissing(LayoutComponentDefinition part) =>
            part.Kind == LayoutComponentKind.ExitPosition && string.IsNullOrWhiteSpace(part.MaterialRoute);

        private static RunCheckItem ExitRouteCheck(LayoutComponentDefinition part, string detail)
        {
            var target = new RunCheckTarget(RunCheckTargetKind.Component, part.Id, Field: "route");
            return new RunCheckItem("ExitRouteMissing", ProjectDocumentDiagnosticSeverity.Error,
                [string.IsNullOrWhiteSpace(part.Name) ? part.Id : part.Name], target, [GoTo("OpenExitRoute", target)], detail);
        }

        // 범위 안이거나 MoveAxis가 아니면 빈 목록. 알람(RunAlarmItemBuilder)도 같은 값을 쓴다.
        public IReadOnlyList<RunCheckFix> AxisTargetFixes(SequenceDefinition sequence, SequenceStepDefinition step)
        {
            if (step.Action != SequenceStepAction.MoveAxis) return [];
            var axis = _project.Axes.FirstOrDefault(item => item.Id == step.TargetId);
            if (axis is null || !TryParseNumber(step.Parameter, out double value)) return [];
            double? min = axis.SoftLimitMin, max = axis.SoftLimitMax;
            if (!(value < min || value > max)) return [];

            string fixedValue = Format(Clamp(value, min, max));
            if (sequence.UnitId is not null && Generated(sequence.UnitId)?.Steps.FirstOrDefault(item => item.Id == step.Id && item.Action == step.Action && item.TargetId == step.TargetId) is { } generated
                && TryParseNumber(generated.Parameter, out double generatedValue) && !(generatedValue < min || generatedValue > max))
                fixedValue = generated.Parameter;

            string minText = min is null ? "" : Format(min.Value), maxText = max is null ? "" : Format(max.Value);
            return [SetValue("SetAxisTarget", StepTarget(sequence, step, "Parameter"), fixedValue, [StepName(sequence, step), Format(value), fixedValue], $"{minText}~{maxText}")];
        }

        private void AddAxisRangeCheck(List<RunCheckItem> items, SequenceDefinition sequence, SequenceStepDefinition step)
        {
            var axisFixes = AxisTargetFixes(sequence, step);
            if (axisFixes.Count == 0) return;
            var axis = _project.Axes.First(item => item.Id == step.TargetId);
            string valueText = axisFixes[0].Arguments[1];
            string minText = axis.SoftLimitMin is null ? "" : Format(axis.SoftLimitMin.Value), maxText = axis.SoftLimitMax is null ? "" : Format(axis.SoftLimitMax.Value);
            var target = StepTarget(sequence, step, "Parameter");
            items.Add(Item("Sequence.AxisTargetOutOfRange", [StepName(sequence, step), valueText, minText, maxText], target, [.. axisFixes, GoTo("GoToStep", target)],
                $"MoveAxis {step.Id}: target {valueText} outside soft limit {minText}..{maxText}", ProjectDocumentDiagnosticSeverity.Error));
        }

        private void AddServoOffCheck(List<RunCheckItem> items, SequenceDefinition sequence, SequenceStepDefinition step)
        {
            if (step.Action != SequenceStepAction.MoveAxis || AxisServoRule.Find(_project, sequence, step.Id, step.TargetId) is not { } servo) return;
            var target = new RunCheckTarget(RunCheckTargetKind.Step, step.Id, sequence.Id);
            string axisName = _project.Axes.First(axis => axis.Id == step.TargetId).Name;
            items.Add(Item("Sequence.AxisServoOff", [StepName(sequence, step), string.IsNullOrEmpty(axisName) ? step.TargetId : axisName], target,
                [.. AxisServoRule.Fixes(_project, sequence, servo), GoTo("GoToStep", target)],
                $"MoveAxis {step.Id}: servo-on output {servo.ChannelId} is OFF", ProjectDocumentDiagnosticSeverity.Error));
        }

        private static void AddTimeoutRangeCheck(List<RunCheckItem> items, SequenceDefinition sequence, SequenceStepDefinition step)
        {
            if (step.TimeoutMs <= SimulationTimeoutLimitMs) return;
            var target = StepTarget(sequence, step, "TimeoutMs");
            string limit = Format(SimulationTimeoutLimitMs);
            string limitSeconds = Seconds(SimulationTimeoutLimitMs);
            items.Add(Item("Sequence.TimeoutAboveSimulationRange", [StepName(sequence, step), Seconds(step.TimeoutMs), limitSeconds], target,
                [SetValue("SetTimeout", target, limit, [StepName(sequence, step), Seconds(step.TimeoutMs), limitSeconds]), GoTo("GoToStep", target)],
                $"{step.Id}: timeoutMs {step.TimeoutMs} exceeds {SimulationTimeoutLimitMs}", ProjectDocumentDiagnosticSeverity.Warning));
        }

        private void AddUnitWithoutSequenceChecks(List<RunCheckItem> items)
        {
            bool anySequence = _sequences.Any(sequence => !string.IsNullOrEmpty(sequence.UnitId));
            foreach (var unit in _units.Values)
            {
                if (!_activeParts.Any(part => part.UnitId == unit.Id) || _sequences.Any(sequence => sequence.UnitId == unit.Id)) continue;
                var target = new RunCheckTarget(RunCheckTargetKind.Unit, unit.Id);
                List<RunCheckFix> fixes = Generated(unit.Id) is { Steps.Count: > 0 } ? [new RunCheckFix(RunCheckFixKind.RegenerateSequence, "GenerateSequence", [], target)] : [];
                items.Add(Item("Unit.NoSequence", [unit.Name], target, fixes, $"Unit {unit.Id} has components but no sequence",
                    anySequence ? ProjectDocumentDiagnosticSeverity.Warning : ProjectDocumentDiagnosticSeverity.Error));
            }
        }

        // 장치가 있는 유닛은 Unit.NoSequence 항목이 이미 [시퀀스 자동 생성]을 주므로 그 항목이 있으면 더하지 않는다.
        private void AddNothingToRunCheck(List<RunCheckItem> items)
        {
            if (_sequences.Sum(sequence => sequence.Steps.Count(step => step is not null)) > 0 || items.Any(item => item.Code == "Unit.NoSequence")) return;
            var target = new RunCheckTarget(RunCheckTargetKind.Project, null);
            // 유닛이 하나도 없으면 같은 심각도(Error) · 같은 고침(장비 구성 열기)으로 유닛 추가를 안내한다.
            string code = _units.Count == 0 ? "Project.NoUnits" : "Project.NothingToRun";
            items.Add(Item(code, [], target, [new RunCheckFix(RunCheckFixKind.OpenSettings, "OpenEquipment", [], target)], _units.Count == 0 ? "No units to run" : "No sequence steps to run"));
        }

        // Match the runtime sensing zone. Rotated conveyors use a conservative bounding box.
        // 같은 판정의 경고는 오류와 중복이라 내지 않는다. 컨베이어가 없는 유닛은 건너뛴다.
        private void AddSensorZoneChecks(List<RunCheckItem> items)
        {
            foreach (var sensor in _activeParts.Where(part => part.Kind == LayoutComponentKind.DigitalSensor && part.UnitId is not null))
            {
                var conveyors = _activeParts.Where(part => part.Kind == LayoutComponentKind.Conveyor && part.UnitId == sensor.UnitId).ToList();
                if (conveyors.Count == 0) continue;
                var centerY = _project.Devices.FirstOrDefault(device => device.Id == sensor.BehaviorBindingId)?.Sensor?.DetectionCenterY;
                var zone = SensorFlowRule.DetectionZone(sensor, centerY);
                bool overlaps = conveyors.Any(conveyor => zone.IntersectsInclusive(Layout.DeterministicMachineLayout.CreateBounds(
                    conveyor.Transform.X, conveyor.Transform.Y, conveyor.Size.Width, conveyor.Size.Height, conveyor.Transform.RotationDegrees)));
                if (overlaps) continue;
                var target = ComponentTarget(sensor.Id);
                items.Add(Item("Sensor.ZoneOffConveyor", [sensor.Name], target, [GoTo("GoToComponent", target)], $"Sensor {sensor.Id}: detection zone does not overlap any conveyor of unit {sensor.UnitId}"));
            }
        }

        // 엔진이 실행 중 거부하는 촬영 · 결과 대기 · 수치 카메라 레시피 문제를 실행 전에 앞당겨 알린다.
        private void AddCameraRecipeChecks(List<RunCheckItem> items)
        {
            var confirmedCheckedDevices = new HashSet<string>(StringComparer.Ordinal);
            foreach (var sequence in _sequences)
            {
                var steps = sequence.Steps.Where(step => step is not null).ToList();
                foreach (var step in steps)
                {
                    if (step.Action == SequenceStepAction.WaitVisionResult)
                    {
                        // 시안 v17:5983 · 7957: 검사 안 함 카메라의 검사 스텝은 판정을 남기지 않고 분기에서 제외된다. 이동은 카메라 부품(검사 연동 탭 전용 이동 종류는 없다).
                        if (_project.Devices.FirstOrDefault(device => device.Id == step.TargetId) is { Camera.Inspection.Provider: CameraInspectionProvider.None } noneDevice
                            && _allParts.Where(item => item.BehaviorBindingId == noneDevice.Id).OrderBy(item => item.ZIndex).ThenBy(item => item.Id, StringComparer.Ordinal).FirstOrDefault() is { } nonePart)
                        {
                            var noneTarget = ComponentTarget(nonePart.Id);
                            items.Add(Item("Sequence.VisionResultNoJudgment", [StepName(sequence, step)], noneTarget, [GoTo("GoToComponent", noneTarget)],
                                $"WaitVisionResult {step.Id}: camera {noneDevice.Id} inspection provider is None", ProjectDocumentDiagnosticSeverity.Warning));
                        }

                        var path = RunCauseStepResolver.PathTo(sequence, step.Id) ?? steps.TakeWhile(item => item.Id != step.Id).ToList();
                        if (path.Any(item => item.Id != step.Id && item.Action == SequenceStepAction.TriggerCamera && item.TargetId == step.TargetId)) continue;
                        var waitTarget = new RunCheckTarget(RunCheckTargetKind.Step, step.Id, sequence.Id);
                        items.Add(Item("Sequence.VisionResultWithoutCapture", [StepName(sequence, step)], waitTarget, [GoTo("GoToStep", waitTarget)],
                            $"WaitVisionResult {step.Id}: no TriggerCamera of {step.TargetId} before it"));
                        continue;
                    }

                    if (step.Action != SequenceStepAction.TriggerCamera || _project.Devices.FirstOrDefault(device => device.Id == step.TargetId) is not { Camera.NumericalInput: { } settings } device) continue;
                    if (step.Parameter != settings.RecipeName)
                    {
                        var target = StepTarget(sequence, step, "Parameter");
                        string[] arguments = [StepName(sequence, step), step.Parameter, settings.RecipeName];
                        items.Add(Item("Sequence.CaptureRecipeMismatch", arguments, target,
                            [SetValue("SetCaptureRecipe", target, settings.RecipeName, arguments), GoTo("GoToStep", target)],
                            $"TriggerCamera {step.Id}: recipe '{step.Parameter}' differs from camera recipe '{settings.RecipeName}'"));
                    }

                    if (settings.ConfirmedVersion == settings.Version || !confirmedCheckedDevices.Add(device.Id)) continue;
                    var part = _allParts.Where(item => item.BehaviorBindingId == device.Id).OrderBy(item => item.ZIndex).ThenBy(item => item.Id, StringComparer.Ordinal).FirstOrDefault();
                    if (part is null) continue;
                    var partTarget = ComponentTarget(part.Id);
                    // 변경 확인은 사용자가 하는 일이라 자동으로 맞추는 SetValue를 주지 않는다.
                    items.Add(Item("Camera.RecipeVersionUnconfirmed", [part.Name, settings.RecipeName, settings.Version.ToString(CultureInfo.InvariantCulture)], partTarget,
                        [new RunCheckFix(RunCheckFixKind.OpenSettings, "OpenCameraSettings", [], partTarget), GoTo("GoToComponent", partTarget)],
                        $"Camera {device.Id}: recipe version {settings.Version} not confirmed (confirmed {settings.ConfirmedVersion})"));
                }
            }
        }

        // 컴파일러는 시야 아래 컨베이어가 없는 라인스캔 카메라를 오류로 내리지 않는다. 촬영 스텝이 있으면 실행 때 거부되므로 Error, 없으면 Warning.
        private void AddScanConveyorChecks(List<RunCheckItem> items)
        {
            foreach (var device in _project.Devices.Where(device => device.Camera?.ScanLength is not null))
            {
                var resolution = MachineProjectRuntimeCameraCompiler.ResolveScanConveyor(_project, device.Id);
                if (resolution.Problem is ScanConveyorProblem.None or ScanConveyorProblem.NotScanCamera || ScanConveyorRule.ScanCameraPart(_project, device.Id) is not { } cameraPart) continue;
                var capture = _sequences.SelectMany(sequence => sequence.Steps.Where(step => step is not null).Select(step => (Sequence: sequence, Step: step)))
                    .FirstOrDefault(item => item.Step.Action == SequenceStepAction.TriggerCamera && item.Step.TargetId == device.Id);
                var fixes = ScanConveyorRule.Fixes(_project, resolution, cameraPart).ToList();
                if (resolution.Problem == ScanConveyorProblem.NoConveyorUnderView && cameraPart.UnitId is { Length: > 0 } unitId
                    && cameraPart.MountedOnComponentId is null && device.Camera is { ScanLength: > 0, Geometry: { AxisId: null } } scan && scan.NumericalInput?.AxisId is null)
                {
                    var parts = _activeParts.Where(part => part.UnitId == unitId).ToArray();
                    var stages = parts.Where(part => part.Kind == LayoutComponentKind.LinearStage).ToArray();
                    if (stages is [var stage] && _project.Axes.FirstOrDefault(axis => axis.Id == stage.BehaviorBindingId) is { } axis
                        && double.IsFinite(axis.MaxVelocity) && axis.MaxVelocity > 0
                        && (!(axis.SoftLimitMin is { } min && axis.SoftLimitMax is { } max) || max - min >= scan.ScanLength))
                    {
                        var target = ComponentTarget(cameraPart.Id);
                        fixes.Insert(0, new RunCheckFix(RunCheckFixKind.SetValue, "MountScanCamera", [], target, stage.Id));
                        if (parts.Count(part => part.Kind == LayoutComponentKind.Camera) == 1
                            && parts.All(part => part.Kind is not (LayoutComponentKind.Conveyor or LayoutComponentKind.RotaryStage or LayoutComponentKind.Robot or LayoutComponentKind.Workpiece))
                            && _units.Values.All(unit => unit.ReceiveFromUnitId != unitId))
                            fixes.Insert(1, new RunCheckFix(RunCheckFixKind.SetValue, "MountScanJig", [], target, stage.Id));
                    }
                }
                if (resolution.Problem == ScanConveyorProblem.NoConveyorUnderView)
                {
                    var target = ComponentTarget(cameraPart.Id);
                    fixes.Add(GoTo("OpenScanCameraMountSettings", target));
                    if (cameraPart.UnitId is { Length: > 0 } settingsUnitId && _units.ContainsKey(settingsUnitId))
                        fixes.Add(GoTo("OpenScanJigMountSettings", target));
                }
                if (capture.Step is not null) fixes.Add(GoTo("GoToStep", new RunCheckTarget(RunCheckTargetKind.Step, capture.Step.Id, capture.Sequence.Id)));
                items.Add(Item($"Camera.Scan{resolution.Problem}", ScanConveyorRule.Arguments(_project, resolution, cameraPart), ComponentTarget(cameraPart.Id), fixes,
                    $"Line-scan camera {device.Id}: {resolution.Problem}", capture.Step is not null ? ProjectDocumentDiagnosticSeverity.Error : ProjectDocumentDiagnosticSeverity.Warning));
            }
        }

        // R117b: HW 트리거 카메라는 입력 신호가 있고 입력 신호 목록에 있어야 촬영이 진행된다. 이동은 카메라 속성(부품).
        private void AddHardwareTriggerChecks(List<RunCheckItem> items)
        {
            foreach (var device in _project.Devices.Where(device => device.Camera is { IsHardwareTrigger: true }))
            {
                string? channelId = device.Camera!.TriggerInputChannelId;
                bool missing = string.IsNullOrWhiteSpace(channelId);
                if (!missing && _project.Channels.Any(channel => channel.Id == channelId && channel.Kind == OpenVisionLab.Machine.Core.Channels.ChannelKind.DigitalInput)) continue;
                var part = _allParts.Where(item => item.BehaviorBindingId == device.Id).OrderBy(item => item.ZIndex).ThenBy(item => item.Id, StringComparer.Ordinal).FirstOrDefault();
                if (part is null) continue;
                var partTarget = ComponentTarget(part.Id);
                items.Add(Item(missing ? "Camera.HwTriggerInputMissing" : "Camera.HwTriggerInputUnknown", missing ? [part.Name] : [part.Name, channelId!], partTarget,
                    [new RunCheckFix(RunCheckFixKind.OpenSettings, "OpenCameraSettings", [], partTarget), GoTo("GoToComponent", partTarget)],
                    missing ? $"Camera {device.Id}: hardware trigger without input signal" : $"Camera {device.Id}: trigger input {channelId} not found"));
            }
        }

        // R5Z73: 외부 검사 프로그램(2D · 3D Studio)이 결과를 기다리는 방식(block)이면 요청마다 그 프로그램에서 검사를 실행해야 한다(현재 연동 규격, 카메라 결과 연동 Block).
        // 첫 고칠 길 [참고용 모드로]는 그 카메라의 결과 연동만 참고용(record)으로 바꾼다. 같은 카메라 장치를 가리키는 부품이 여럿이면 첫 부품 하나만 낸다.
        private void AddExternalInspectionPerRequestChecks(List<RunCheckItem> items)
        {
            foreach (var device in _project.Devices.Where(device => device is { Kind: DeviceKind.Camera, Camera.Inspection: { Mode: CameraInspectionResultMode.Block, Provider: CameraInspectionProvider.External2D or CameraInspectionProvider.External3D } }))
            {
                var part = _activeParts.Where(item => item.Kind == LayoutComponentKind.Camera && item.BehaviorBindingId == device.Id).OrderBy(item => item.ZIndex).ThenBy(item => item.Id, StringComparer.Ordinal).FirstOrDefault();
                if (part is null) continue;
                var target = ComponentTarget(part.Id);
                string studio = device.Camera!.Inspection!.Provider == CameraInspectionProvider.External2D ? "2D Studio" : "3D Studio";
                items.Add(Item("Camera.ExternalPerRequest", [studio], target,
                    [SetValue("UseReferenceMode", target with { Field = "Camera.InspectionMode" }, "record", []), GoTo("GoToComponent", target)],
                    $"Camera {device.Id}: external inspection in block mode needs a run in {studio} for every request", ProjectDocumentDiagnosticSeverity.Warning));
            }
        }

        // R486: 로봇 NG 놓기 점(P3)이 짝 출구 상자 바닥(X ±배출 영역/2 · Y ±32 mm) 밖이면 경고. 짝이 없으면 내지 않는다.
        internal void AddNgPlaceMismatchChecks(List<RunCheckItem> items)
        {
            foreach (var part in _allParts.Where(item => item.Kind == LayoutComponentKind.Robot && !string.IsNullOrEmpty(item.BehaviorBindingId)))
            {
                var point = _project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Robot?.Points.FirstOrDefault(candidate => candidate.Id == "p3");
                if (point is null || FindNgPairExit(_allParts, point.X, point.Y) is not { } exit) continue;
                if (Math.Abs(exit.Transform.X - point.X) <= exit.Size.Width / 2 && Math.Abs(exit.Transform.Y - point.Y) <= NgPlaceBoxHalfDepth) continue;
                var target = ComponentTarget(part.Id);
                string exitX = Format(exit.Transform.X), exitY = Format(exit.Transform.Y);
                items.Add(Item("Robot.NgPlaceMismatch", ["P3", Format(point.X), Format(point.Y), exit.Name, exitX, exitY], target,
                    [SetValue("MatchNgPlace", target with { Field = "RobotPoint.P3" }, $"{exitX};{exitY}", [exit.Name]), GoTo("GoToComponent", target)],
                    $"Robot {part.Id}: NG place point p3 ({Format(point.X)}, {Format(point.Y)}) is outside pair exit {exit.Id} box", ProjectDocumentDiagnosticSeverity.Warning));
            }
        }

        // R5ZB0: 테이블 · 로봇 · 푸셔가 있는 유닛에서 로봇 놓는 자리가 직접 좌표(null이 아니고 테이블 부품 id가 아님)이면 경고한다. null이면 생성기가 푸셔가 있을 때 투입 칸으로 정하므로 내지 않는다.
        // 컨베이어가 있거나 테이블이 1개가 아닌 유닛은 건너뛴다(편집기 PlaceTableCandidate · 생성기 PlanFeedSlot과 같은 조건). 줄은 점검 목록 맨 앞에 둔다.
        internal void AddRobotNotOnTableChecks(List<RunCheckItem> items)
        {
            bool multipleUnits = _project.Stations.SelectMany(station => station.Units).Count() > 1;
            foreach (var unit in _units.Values)
            {
                var sequence = _sequences.FirstOrDefault(candidate => candidate.UnitId == unit.Id);
                if (sequence is null || !sequence.Steps.Any(step => step is not null)) continue;
                var parts = _allParts.Where(part => part.UnitId == unit.Id).ToList();
                if (parts.Any(part => part.Kind == LayoutComponentKind.Conveyor)) continue;
                var tables = parts.Where(part => part.Kind == LayoutComponentKind.RotaryStage
                    && _project.Devices.Any(device => device.Kind == DeviceKind.IndexTable && device.IndexTable?.RotaryStageComponentId == part.Id)).ToList();
                var robot = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Robot
                    && _project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Robot is not null);
                bool hasPusher = parts.Any(part => part.Kind == LayoutComponentKind.PneumaticCylinder && part.MountedOnComponentId is null && part.Preset is not ("gripper" or "vacuum"));
                if (tables.Count != 1 || robot is null || !hasPusher) continue;
                string? placeTable = _project.Devices.First(device => device.Id == robot.BehaviorBindingId).Robot!.PlaceTable;
                if (placeTable is null || placeTable == tables[0].Id) continue;
                var target = UnitTarget(sequence);
                // 유닛 이름 머리("이름: ")는 이어 붙인 글이라 Studio가 ID를 이름으로 바꾸지 못한다. 이름이 빈 유닛은 머리를 빼고 [열기] 대상(유닛)으로 구분한다.
                items.Insert(0, Item("Robot.NotOnTable", [multipleUnits && !string.IsNullOrWhiteSpace(unit.Name) ? unit.Name + ": " : ""], target,
                    [new RunCheckFix(RunCheckFixKind.RegenerateSequence, "PlaceOnTable", [robot.Id], target), GoTo("GoToComponent", ComponentTarget(robot.Id))],
                    $"Robot {robot.Id} of unit {unit.Id} does not put products on table {tables[0].Id}", ProjectDocumentDiagnosticSeverity.Warning));
            }
        }

        // R5T3: 투입 위치에 이송 장치 연결이 없다. 그 유닛의 첫 컨베이어(없으면 회전 테이블)로 연결하는 고칠 길을 앞에 둔다.
        // shortcut: 투입 위치 삭제 고칠 길은 새로 만들지 않고 장치 보기만 둔다, 삭제 경로(스텝 참조 확인 · 되돌리기)가 점검 목록에 생기면 그 길을 붙인다.
        private void AddFeedConnectionChecks(List<RunCheckItem> items)
        {
            if (!_project.MaterialFlow.Enabled) return;
            foreach (var feed in _activeParts.Where(part => part.Kind == LayoutComponentKind.FeedPosition && !string.IsNullOrEmpty(part.UnitId) && string.IsNullOrEmpty(part.MaterialConveyorId)))
            {
                var layout = _project.Layouts.FirstOrDefault(layout => layout.Id == _project.Simulation.ActiveLayoutId) ?? _project.Layouts.FirstOrDefault();
                if (layout is not null && MachineProjectRuntimeLayoutCompiler.HasMaterialPositionCarrier(_project, layout, feed)) continue;
                var target = ComponentTarget(feed.Id);
                string feedName = string.IsNullOrWhiteSpace(feed.Name) ? feed.Id : feed.Name;
                var carrier = _activeParts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Conveyor && part.UnitId == feed.UnitId)
                    ?? _activeParts.FirstOrDefault(part => part.Kind == LayoutComponentKind.RotaryStage && part.UnitId == feed.UnitId
                        && _project.Devices.Any(device => device.IndexTable?.RotaryStageComponentId == part.Id));
                if (carrier is null)
                {
                    items.Add(Item("FeedPosition.NoCarrier", [feedName], target, [GoTo("GoToComponent", target)], $"Feed position {feed.Id}: unit {feed.UnitId} has no conveyor or rotary table"));
                    continue;
                }

                string carrierName = string.IsNullOrWhiteSpace(carrier.Name) ? carrier.Id : carrier.Name;
                items.Add(Item("FeedPosition.NotConnected", [feedName], target,
                    [SetValue("ConnectFeedToConveyor", new RunCheckTarget(RunCheckTargetKind.Component, feed.Id, null, "MaterialConveyorId"), carrier.Id, [carrierName]), GoTo("GoToComponent", target)],
                    $"Feed position {feed.Id} has no conveyor connection"));
            }
        }

        // 사용자 결정 2026-12-05: 투입 스텝이 있어야 하는 유닛 시퀀스(FeedStepRule.MissingFeed)에 투입 스텝이 없으면 실행해도 제품이 들어오지 않는다. 실행은 막지 않는다(경고).
        // 고칠 길은 그 시퀀스 첫 스텝(투입 스텝을 넣을 자리)을 여는 이동이다. 받는 유닛 · 유닛 밖 시퀀스는 규칙에서 빠진다.
        private void AddMissingFeedChecks(List<RunCheckItem> items)
        {
            foreach (var sequence in FeedStepRule.MissingFeed(_project))
            {
                var first = sequence.Steps.First(step => step is not null);
                var target = new RunCheckTarget(RunCheckTargetKind.Step, first.Id, sequence.Id);
                string owner = sequence.UnitId is { } unitId && _units.TryGetValue(unitId, out var unit) ? UnitName(unit) : sequence.Name;
                items.Add(Item("Sequence.NoFeedStep", [owner], target, [GoTo("GoToStep", target)],
                    $"Sequence {sequence.Id} of unit {sequence.UnitId} has no feed step", ProjectDocumentDiagnosticSeverity.Warning));
            }
        }

        // R5T4 · R5T4b: 앞 유닛과의 제품 넘김. 실행 대상 유닛을 알 수 없어 모든 유닛을 실행 대상으로 본다.
        private void AddUnitChainChecks(List<RunCheckItem> items)
        {
            var units = _project.Stations.SelectMany(station => station.Units).ToList();
            for (int index = 1; index < units.Count; index++)
            {
                var unit = units[index];
                var previous = units[index - 1];
                var unitSequence = _sequences.FirstOrDefault(sequence => sequence.UnitId == unit.Id);
                var unitTarget = new RunCheckTarget(RunCheckTargetKind.Unit, unit.Id, unitSequence?.Id);
                string[] names = [UnitName(unit), UnitName(previous)];
                bool previousFeeds = HasStep(previous.Id, SequenceStepAction.FeedUnitWorkpiece, SequenceStepAction.FeedWorkpiece);
                if (string.IsNullOrEmpty(unit.ReceiveFromUnitId))
                {
                    if (HasStep(unit.Id, SequenceStepAction.FeedUnitWorkpiece, SequenceStepAction.FeedWorkpiece) && previousFeeds
                        && (HasStep(previous.Id, SequenceStepAction.EjectUnitWorkpiece, SequenceStepAction.EjectWorkpiece)
                            || _activeParts.Any(part => part.Kind == LayoutComponentKind.ExitPosition && part.UnitId == previous.Id)))
                        items.Add(Item("Unit.NewProductNotReceived", names, unitTarget,
                            [SetValue("ReceiveFromPreviousUnit", new RunCheckTarget(RunCheckTargetKind.Unit, unit.Id, unitSequence?.Id, "ReceiveFromUnitId"), previous.Id, [names[1]])],
                            $"Unit {unit.Id} starts with a new product; product finished by {previous.Id} is not passed on", ProjectDocumentDiagnosticSeverity.Information));
                    continue;
                }

                if (unit.ReceiveFromUnitId != previous.Id || previousFeeds || !string.IsNullOrEmpty(previous.ReceiveFromUnitId)
                    || _allParts.Any(part => part.Kind == LayoutComponentKind.Workpiece && part.UnitId == previous.Id)) continue;
                var conveyor = _activeParts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Conveyor && part.UnitId == previous.Id);
                var proposal = new LayoutComponentDefinition
                {
                    Kind = LayoutComponentKind.FeedPosition,
                    UnitId = previous.Id,
                    MaterialConveyorId = conveyor?.Id,
                    Transform = new Transform2D { X = conveyor is null ? 0 : conveyor.Transform.X - conveyor.Size.Width / 2, Y = conveyor?.Transform.Y ?? 0 },
                    Size = new Size2D { Width = 80, Height = 40 }
                };
                items.Add(Item("Unit.NothingToReceive", names, unitTarget,
                    [new RunCheckFix(RunCheckFixKind.AddComponent, "AddFeedPosition", [names[1]], new RunCheckTarget(RunCheckTargetKind.Unit, previous.Id, _sequences.FirstOrDefault(sequence => sequence.UnitId == previous.Id)?.Id),
                        $"feed:{previous.Id}", null, proposal)],
                    $"Unit {unit.Id} receives from {previous.Id}, which has no feed step or fixed product", ProjectDocumentDiagnosticSeverity.Warning));
            }
        }

        // 역할 실습 R2(로봇 두 대, 2026-12-06) 결함 2: 고정 지그 유닛의 다른 로봇이 집기 확인(진공 · 그립 ON)을 기다리는 스텝이 있으면 실행 중 확인 대기 시간 초과로 멈춘다.
        // 실행은 막지 않고(경고) 그 스텝으로 가는 단추와 로봇 보기 단추를 단다. 로봇 사이 인계는 아직 없는 기능이라 고치기 단추는 없다.
        internal void AddFixedJigOtherRobotChecks(List<RunCheckItem> items)
        {
            foreach (var sequence in _sequences.Where(sequence => !string.IsNullOrEmpty(sequence.UnitId)))
            {
                var reported = new HashSet<string>(StringComparer.Ordinal);
                foreach (var step in sequence.Steps.Where(step => step is not null && step.Action == SequenceStepAction.WaitSignal
                             && step.Parameter?.Trim().ToLowerInvariant() is "true" or "1"))
                {
                    if (OtherRobotOnFixedJig(_project, sequence.UnitId, step.TargetId) is not { } pair || !reported.Add(pair.Robot.Id)) continue;
                    var target = new RunCheckTarget(RunCheckTargetKind.Step, step.Id, sequence.Id);
                    items.Add(Item("Robot.NotFixedJigPicker", [pair.Robot.Name, pair.JigRobot.Name, StepName(sequence, step)], target,
                        [GoTo("GoToStep", target), GoTo("GoToComponent", ComponentTarget(pair.Robot.Id))],
                        $"Robot {pair.Robot.Id} waits for a grip in unit {sequence.UnitId}, but only {pair.JigRobot.Id} picks the fixed jig product", ProjectDocumentDiagnosticSeverity.Warning));
                }
            }
        }

        // R5N2: 로봇 없는 유닛에 투입 위치와 촬영 · 판정 스텝이 있는데 배출 위치가 하나도 없다. R5D9: 로봇 + 컨베이어 유닛에 OK(NG가 아닌) 배출 위치가 없다.
        // 고칠 길은 컨베이어 끝(로봇이면 로봇 두 번째 티칭 점 아래 컨베이어 끝)에 배출 위치를 넣는 것이다. 배치 · 되돌리기 · 재생성은 Studio가 맡는다.
        private void AddExitPositionChecks(List<RunCheckItem> items)
        {
            foreach (var sequence in _sequences.Where(sequence => !string.IsNullOrEmpty(sequence.UnitId)).GroupBy(sequence => sequence.UnitId, StringComparer.Ordinal).Select(group => group.First()))
            {
                string unitId = sequence.UnitId!;
                if (!HasStep(unitId, SequenceStepAction.TriggerCamera, SequenceStepAction.WaitVisionResult)) continue;
                var unitParts = _activeParts.Where(part => part.UnitId == unitId).ToList();
                var robot = unitParts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Robot);
                var conveyors = unitParts.Where(part => part.Kind == LayoutComponentKind.Conveyor).ToList();
                var exits = unitParts.Where(part => part.Kind == LayoutComponentKind.ExitPosition).ToList();
                string code;
                string fixCode;
                LayoutComponentDefinition? conveyor;
                if (robot is null)
                {
                    if (exits.Count > 0 || !unitParts.Any(part => part.Kind == LayoutComponentKind.FeedPosition)) continue;
                    (code, fixCode, conveyor) = ("Unit.NoExitPosition", "AddExitPosition", conveyors.FirstOrDefault());
                }
                else
                {
                    if (conveyors.Count == 0 || exits.Any(part => part.MaterialRoute != "NG")) continue;
                    var point = _project.Devices.FirstOrDefault(device => device.Id == robot.BehaviorBindingId)?.Robot?.Points is { Count: >= 2 } points ? points[1] : null;
                    conveyor = point is null ? null : conveyors.FirstOrDefault(part => Math.Abs(point.X - part.Transform.X) <= part.Size.Width / 2 && Math.Abs(point.Y - part.Transform.Y) <= part.Size.Height / 2);
                    (code, fixCode, conveyor) = ("Unit.NoOkExitPosition", "AddOkExitPosition", conveyor ?? conveyors[0]);
                }

                var proposal = new LayoutComponentDefinition
                {
                    Kind = LayoutComponentKind.ExitPosition,
                    UnitId = unitId,
                    MaterialConveyorId = conveyor?.Id,
                    Transform = new Transform2D { X = conveyor is null ? 0 : conveyor.Transform.X + conveyor.Size.Width / 2 - 50, Y = conveyor?.Transform.Y ?? 0 },
                    Size = new Size2D { Width = 80, Height = 40 }
                };
                items.Add(Item(code, [], UnitTarget(sequence), [new RunCheckFix(RunCheckFixKind.AddComponent, fixCode, [], UnitTarget(sequence), $"exit:{unitId}", null, proposal)],
                    $"Unit {unitId}: {code}", ProjectDocumentDiagnosticSeverity.Warning));
            }
        }

        private void AddSequenceFlowChecks(List<RunCheckItem> items)
        {
            foreach (var sequence in _sequences)
            {
                var steps = sequence.Steps;
                foreach (var problem in SequenceFlowProblems.Find(sequence))
                {
                    var step = steps[problem.StepIndex];
                    var target = StepTarget(sequence, step, "NextStepId");
                    string[] arguments = problem.Kind == SequenceFlowProblemKind.Cycle
                        ? [StepName(sequence, step), StepName(sequence, steps[problem.TargetIndex])] : [StepName(sequence, step)];
                    items.Add(Item($"FlowReadiness.{problem.Kind}", arguments, target, [GoTo("GoToStep", target)],
                        $"{sequence.Id}: {problem.Kind} at {step.Id}", ProjectDocumentDiagnosticSeverity.Warning));
                }
                for (int i = 0; i < steps.Count; i++)
                {
                    if (steps[i] is not { Action: SequenceStepAction.BranchInspection, FailureStepId.Length: > 0 } branch
                        || branch.FailureStepId != (string.IsNullOrWhiteSpace(branch.NextStepId) ? steps.ElementAtOrDefault(i + 1)?.Id : branch.NextStepId)) continue;
                    var target = StepTarget(sequence, branch, "FailureStepId");
                    items.Add(Item("FlowReadiness.SameBranch", [StepName(sequence, branch)], target, [GoTo("GoToStep", target)],
                        $"{sequence.Id}: both verdicts lead to {branch.FailureStepId}", ProjectDocumentDiagnosticSeverity.Warning));
                }
            }
        }

        private void AddSensorFlowChecks(List<RunCheckItem> items)
        {
            if (_layoutInvalid || !_project.MaterialFlow.Enabled) return;
            foreach (var sequence in _sequences)
            foreach (var path in SensorFlowRule.CheckPaths(sequence))
            {
                if (SensorFlowRule.Analyze(_project, sequence, path) is not { } flow) continue;
                AddNgExitChecks(items, sequence, path, flow);
                foreach (var wait in flow.Waits)
                {
                    if (wait.Issue is null || items.Any(item => item.Code == "Sensor.ZoneOffConveyor" && item.Target.Id == wait.Part.Id)) continue;
                    var target = new RunCheckTarget(RunCheckTargetKind.Step, wait.Step.Id, sequence.Id);
                    string name = RunAlarmItemBuilder.PartName(wait.Part, wait.Part.Id);
                    string[] arguments = wait.Issue == SensorFlowRule.Problem.Order && wait.Previous is { } previous
                        ? [RunAlarmItemBuilder.PartName(previous, previous.Id), Format(previous.Transform.X), name, Format(wait.Part.Transform.X)]
                        : [name];
                    items.Add(Item($"FlowReadiness.{wait.Issue}", arguments, target,
                        [GoTo("GoToStep", target), GoTo("GoToComponent", ComponentTarget(wait.Part.Id))],
                        $"Unit {sequence.UnitId}, step {wait.Step.Id}, sensor {wait.Part.Id}: {wait.Issue}", ProjectDocumentDiagnosticSeverity.Warning));
                }

                if (flow.HasExit && flow.HasEjection || items.Any(item => item.Code == "Unit.NoExitPosition" && item.Target.Id == sequence.UnitId)) continue;
                var unit = UnitTarget(sequence);
                var code = flow.HasExit ? "FlowReadiness.MissingEject" : "FlowReadiness.MissingExit";
                items.Add(Item(code, [UnitName(_units[sequence.UnitId!])], unit, [GoTo("GoToSequence", unit)],
                    $"Unit {sequence.UnitId}: {code}", ProjectDocumentDiagnosticSeverity.Warning));
            }
        }

        private void AddNgExitChecks(List<RunCheckItem> items, SequenceDefinition sequence,
            IReadOnlyList<SequenceStepDefinition> path, SensorFlowRule flow)
        {
            if (!flow.HasEjection || path.Where(step => step.Action == SequenceStepAction.EjectUnitWorkpiece).ToArray() is not [var eject]) return;
            var parts = _activeParts.Where(part => part.UnitId == sequence.UnitId).ToList();
            var exits = parts.Where(part => part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute == "NG").ToList();
            var namedExit = exits.FirstOrDefault(part => part.Id == eject.TargetId);
            if (namedExit is null && (eject.TargetId != sequence.UnitId || eject.Parameter != "NG")) return;
            var belt = parts.Single(part => part.Kind == LayoutComponentKind.Conveyor);
            string channel = _project.Devices.Single(device => device.Id == belt.BehaviorBindingId).Conveyor!.RunCommandChannelId;
            var pushers = parts.Where(part => part.Kind == LayoutComponentKind.PneumaticCylinder && part.Preset is not ("gripper" or "vacuum"))
                .Select(part => (Part: part, Routing: MachineProjectRuntimeCompiler.CreateUnitMaterialPusherConfiguration(_project, part, parts),
                    LinkedExitId: _project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Properties?.GetValueOrDefault(MaterialFlowRuntimeProviders.PusherExitKey)))
                .Where(pair => pair.Routing is not null).ToArray();
            var commanded = new HashSet<string>(StringComparer.Ordinal);
            LayoutComponentDefinition? last = null;
            IReadOnlyList<string>? lastDeclaredExits = null;
            bool moved = false;
            foreach (var step in path.TakeWhile(step => step != eject))
            {
                if (step.Action is not (SequenceStepAction.SetSignal or SequenceStepAction.SetChannel)
                    || step.Parameter?.Trim().ToLowerInvariant() is not ("true" or "1")) continue;
                if (step.TargetId == channel && last is not null) moved = true;
                var match = pushers.FirstOrDefault(pair => pair.Routing!.ExtendChannelId == step.TargetId);
                if (match.Part is not { } pusher) continue;
                commanded.Add(pusher.Id);
                if (last is not null && last != pusher && !moved)
                {
                    var target = new RunCheckTarget(RunCheckTargetKind.Step, step.Id, sequence.Id);
                    items.Add(Item("FlowReadiness.TwoPushers", [Name(last), Format(last.Transform.X), Name(pusher), Format(pusher.Transform.X)],
                        target, [GoTo("GoToStep", target), GoTo("GoToComponent", ComponentTarget(pusher.Id))],
                        $"{sequence.Id}: {last.Id} and {pusher.Id} extend without transport", ProjectDocumentDiagnosticSeverity.Information));
                }
                last = pusher;
                lastDeclaredExits = match.Routing!.DeclaredExitIds;
                moved = false;
            }

            var ejectTarget = new RunCheckTarget(RunCheckTargetKind.Step, eject.Id, sequence.Id);
            var linked = pushers.Where(pair => pair.LinkedExitId is not null).ToArray();
            if (linked.Length != 0)
            {
                // Physical contact belongs to the linked pusher and exit. An X match proves neither.
                if (linked is [var connection] && (namedExit ?? exits.FirstOrDefault()) is { } selected)
                {
                    if (connection.LinkedExitId != selected.Id)
                        AddPusherWarning("PusherExitMismatch", connection.Part, selected);
                    else if (!commanded.Contains(connection.Part.Id))
                        AddPusherWarning("PusherNotCommanded", connection.Part, selected);
                }
                return;
            }

            if (namedExit is not null && last is not null && lastDeclaredExits is not null && !lastDeclaredExits.Contains(namedExit.Id))
            {
                AddPusherWarning("PusherExitMismatch", last, namedExit);
                return;
            }

            if (exits.Count == 0 && last is not null && !parts.Any(part => part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute is "COMMON" or "auto"))
                items.Add(Item("FlowReadiness.NoNgExit", [Name(last)], ejectTarget, [GoTo("GoToStep", ejectTarget), GoTo("GoToComponent", ComponentTarget(last.Id))],
                    $"{sequence.Id}: NG pusher {last.Id} without exit", ProjectDocumentDiagnosticSeverity.Warning));
            // Several exits can be selected by contact or proximity at runtime. Do not guess which one.
            if (exits.Count != 1 || exits[0].MaterialSlots is not null || exits[0].MaterialConveyorId != belt.Id || !(exits[0].Size.Width > 0)) return;
            var exit = exits[0];
            double low = exit.Transform.X - exit.Size.Width / 2, high = exit.Transform.X + exit.Size.Width / 2;
            var openExit = GoTo("OpenExitZone", ComponentTarget(exit.Id) with { Field = "zone" });
            if (last is not null && (last.Transform.X < low || last.Transform.X > high))
                items.Add(Item("FlowReadiness.PusherExit", [Name(last), Format(last.Transform.X), Name(exit), Format(low), Format(high)],
                    ejectTarget, [GoTo("GoToComponent", ComponentTarget(last.Id)), openExit, GoTo("GoToStep", ejectTarget)],
                    $"{sequence.Id}: {last.Id} outside {exit.Id}", ProjectDocumentDiagnosticSeverity.Warning));
            if (flow.EjectStop is not { } stop || !(stop.X < low || stop.X > high) || flow.Waits.Any(wait => wait.Issue is not null)) return;

            string code = "FlowReadiness.NgStop";
            var arguments = new List<string> { Format(stop.X), Name(exit), Format(low), Format(high) };
            var fixes = new List<RunCheckFix> { GoTo("GoToStep", ejectTarget), openExit };
            if (stop.Delay is { } delay && !moved && (last is null || last.Transform.X >= low && last.Transform.X <= high)
                && !path.SkipWhile(step => step != delay).TakeWhile(step => step != eject)
                    .Any(step => step.Action is SequenceStepAction.BranchInspection or SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult))
            {
                double duration = Math.Round(stop.Seconds + (exit.Transform.X - stop.X) / stop.Speed, 1, MidpointRounding.AwayFromZero);
                double predicted = stop.WithDelay(duration);
                if (duration is > 0 and <= 120 && predicted >= low && predicted <= high && predicted <= belt.Transform.X + belt.Size.Width / 2)
                {
                    code = "FlowReadiness.NgStopFix";
                    arguments.AddRange([StepName(sequence, delay), Format(stop.Seconds), Format(duration), Format(predicted)]);
                    var delayTarget = StepTarget(sequence, delay, "Parameter");
                    fixes[0] = GoTo("GoToStep", delayTarget);
                    fixes.Insert(0, SetValue("SetNgDelay", delayTarget, Format(duration), [Format(stop.Seconds), Format(duration)]));
                }
            }
            items.Add(Item(code, arguments, ejectTarget, fixes, $"{sequence.Id}: predicted X {stop.X} outside {exit.Id}", ProjectDocumentDiagnosticSeverity.Warning));

            void AddPusherWarning(string code, LayoutComponentDefinition pusher, LayoutComponentDefinition selectedExit) =>
                items.Add(Item($"FlowReadiness.{code}", [Name(pusher), Name(selectedExit)], ejectTarget,
                    [GoTo("GoToStep", ejectTarget), GoTo("GoToComponent", ComponentTarget(pusher.Id)),
                        GoTo("OpenExitZone", ComponentTarget(selectedExit.Id) with { Field = "zone" })],
                    $"{sequence.Id}: {code} at {eject.Id} for {pusher.Id} and {selectedExit.Id}", ProjectDocumentDiagnosticSeverity.Warning));

            static string Name(LayoutComponentDefinition part) => RunAlarmItemBuilder.PartName(part, part.Id);
        }

        private void AddUnusedExitChecks(List<RunCheckItem> items)
        {
            if (_layoutInvalid) return;
            foreach (var exit in _activeParts.Where(part => part.Kind == LayoutComponentKind.ExitPosition && IsUnusedExit(part)))
            {
                // 배출 스텝을 빠뜨린 단일 이송 경로에 배출구 삭제를 동시에 제안하지 않는다.
                if (items.Any(item => item.Code == "FlowReadiness.MissingEject" && item.Target.Id == exit.UnitId)) continue;
                var target = ComponentTarget(exit.Id);
                // 이름이 빈 배출 위치는 부품 ID를 넘기고 Studio가 화면 이름으로 바꾼다(문구에 ID 괄호를 두지 않는다, 사용자 지시 2026-12-03).
                items.Add(Item("Unit.UnusedExit", [string.IsNullOrWhiteSpace(exit.Name) ? exit.Id : exit.Name], target,
                    [new RunCheckFix(RunCheckFixKind.RemoveComponent, "RemoveUnusedExit", [], target), GoTo("GoToComponent", target)],
                    $"Exit {exit.Id} is not referenced by a sequence or another component.", ProjectDocumentDiagnosticSeverity.Warning));
            }
        }

        internal bool IsUnusedExit(LayoutComponentDefinition exit)
        {
            if (exit.Kind != LayoutComponentKind.ExitPosition || exit.UnitId is not { } unitId || !_activeParts.Contains(exit)) return false;
            if (_project.Sequences.Any(sequence => sequence is null || sequence.Steps?.Any(step => step is null) != false)) return false;
            var sequences = _sequences.Where(sequence => sequence.UnitId == unitId).ToArray();
            if (!sequences.Any(sequence => sequence.Steps.Any(step => step is { Action: not (SequenceStepAction.None or SequenceStepAction.Complete) })))
                return false;

            // Unit-targeted ejection resolves the position at runtime. NG positions also participate in pusher routing.
            if (sequences.Any(sequence => sequence.Steps.Any(step => step is { Action: SequenceStepAction.EjectUnitWorkpiece } && step.TargetId == unitId)
                || exit.MaterialRoute == "NG" && HasPusherStep(sequence, unitId))) return false;

            return new LayoutComponentAuthoringService().GetRemovalImpacts(_project, [exit.Id]).Count == 0;
        }

        // R451: 판정(카메라) · 배출 위치 · (푸셔 또는 NG 배출 위치)가 있는 컨베이어 유닛(로봇 없음)에 판정 분기 스텝이 없으면 NG 제품도 OK 출구로 나간다.
        // 고칠 길은 유닛 시퀀스 다시 만들기(고친 값 유지)이며, 판정 분기 · 푸셔 NG 경로 · NG 배출 박스는 생성기가 만든다. 적용 · 되돌리기는 Studio가 맡는다.
        private void AddMissingBranchChecks(List<RunCheckItem> items)
        {
            foreach (var sequence in _sequences.Where(sequence => !string.IsNullOrEmpty(sequence.UnitId)).GroupBy(sequence => sequence.UnitId, StringComparer.Ordinal).Select(group => group.First()))
            {
                string unitId = sequence.UnitId!;
                if (!HasStep(unitId, SequenceStepAction.TriggerCamera, SequenceStepAction.WaitVisionResult) || HasStep(unitId, SequenceStepAction.BranchInspection)) continue;
                var unitParts = _activeParts.Where(part => part.UnitId == unitId).ToList();
                if (unitParts.Any(part => part.Kind == LayoutComponentKind.Robot) || !unitParts.Any(part => part.Kind == LayoutComponentKind.Conveyor)) continue;
                var exits = unitParts.Where(part => part.Kind == LayoutComponentKind.ExitPosition).ToList();
                bool hasNgWay = exits.Any(part => part.MaterialRoute == "NG")
                    || unitParts.Any(part => part.Kind == LayoutComponentKind.PneumaticCylinder && part.MountedOnComponentId is null && part.Preset is not ("gripper" or "vacuum"));
                if (exits.Count == 0 || !hasNgWay) continue;
                if (_sequences.Where(s => s.UnitId == unitId).Any(s => HasSeparateJudgmentExits(s, exits))) continue;
                var okExit = exits.FirstOrDefault(part => part.MaterialRoute != "NG") ?? exits[0];
                items.Add(Item("Unit.NoBranchNgPath", [okExit.Name], UnitTarget(sequence),
                    [new RunCheckFix(RunCheckFixKind.RegenerateSequence, "AddBranch", [], UnitTarget(sequence))],
                    $"Unit {unitId}: no BranchInspection step, NG products leave through {okExit.Id}", ProjectDocumentDiagnosticSeverity.Warning));
            }
        }

        // 시안 R350 ④(H:24010~24019): 판정하는 검사 스텝이 있는 컨베이어 유닛(로봇 없음)에 판정 분기 · NG 배출 위치 · 푸셔가 모두 없으면 NG 제품도 OK 출구로 나간다.
        // R451(AddMissingBranchChecks)은 NG로 갈 길(NG 배출 위치나 푸셔)이 있을 때의 경고이고, 이 경고는 그 길이 아예 없을 때다. 실행은 막지 않는다.
        // 고칠 길: [푸셔 넣기] · [배출 위치 넣기](NG 배출 위치, 라이브러리 추가와 같은 길이라 자동 생성이 켜져 있으면 판정 분기로 다시 만든다) · [수정할 곳 열기](판정 대기 스텝).
        private void AddNoNgPathChecks(List<RunCheckItem> items)
        {
            foreach (var sequence in _sequences.Where(sequence => !string.IsNullOrEmpty(sequence.UnitId)).GroupBy(sequence => sequence.UnitId, StringComparer.Ordinal).Select(group => group.First()))
            {
                if (NoNgPathOkExit(sequence.UnitId!) is not { } okExit) continue;
                var target = UnitTarget(sequence);
                var fixes = new List<RunCheckFix>
                {
                    new(RunCheckFixKind.AddComponent, "AddNgPusher", [], target, $"pusher:{sequence.UnitId}"),
                    new(RunCheckFixKind.AddComponent, "AddNgExit", [], target, $"ng-exit:{sequence.UnitId}")
                };
                if (sequence.Steps.FirstOrDefault(step => step is { Action: SequenceStepAction.WaitVisionResult }) is { } judge)
                    fixes.Add(GoTo("GoToStep", new RunCheckTarget(RunCheckTargetKind.Step, judge.Id, sequence.Id)));
                items.Add(Item("Unit.NoNgPath", [okExit.Name], target, fixes,
                    $"Unit {sequence.UnitId}: no BranchInspection, NG exit position or pusher; NG products leave through {okExit.Id}", ProjectDocumentDiagnosticSeverity.Warning));
            }
        }

        // 위 경고의 조건. 해당하면 NG 제품이 나갈 OK 출구(유닛 대상 배출이 고르는 자리, 없으면 첫 배출 위치), 아니면 null.
        public LayoutComponentDefinition? NoNgPathOkExit(string unitId)
        {
            if (HasStep(unitId, SequenceStepAction.BranchInspection)) return null;
            var unitParts = _activeParts.Where(part => part.UnitId == unitId).ToList();
            if (unitParts.Any(part => part.Kind == LayoutComponentKind.Robot) || !unitParts.Any(part => part.Kind == LayoutComponentKind.Conveyor)) return null;
            var exits = unitParts.Where(part => part.Kind == LayoutComponentKind.ExitPosition).ToList();
            if (exits.Count == 0 || exits.Any(part => part.MaterialRoute == "NG")
                || unitParts.Any(part => part.Kind == LayoutComponentKind.PneumaticCylinder && part.MountedOnComponentId is null && part.Preset is not ("gripper" or "vacuum")))
                return null;
            // 판정하는 검사: 판정 공급자가 "없음"이 아닌 카메라의 판정 대기 스텝(생성기 Inspects와 같은 규칙).
            bool judged = _sequences.Where(sequence => sequence.UnitId == unitId).SelectMany(sequence => sequence.Steps)
                .Any(step => step is { Action: SequenceStepAction.WaitVisionResult }
                    && _project.Devices.FirstOrDefault(device => device.Id == step.TargetId)?.Camera?.Inspection?.Provider != CameraInspectionProvider.None);
            if (!judged) return null;
            return exits.FirstOrDefault(part => part.MaterialRoute == "OK") ?? exits.FirstOrDefault(part => part.MaterialRoute is "auto" or "COMMON") ?? exits[0];
        }

        // A wait may directly route a failed inspection to a different named exit.
        private static bool HasSeparateJudgmentExits(SequenceDefinition sequence, List<LayoutComponentDefinition> exits)
        {
            foreach (var wait in sequence.Steps)
            {
                if (wait is not { Action: SequenceStepAction.WaitVisionResult, FailureStepId.Length: > 0 }
                    || wait.NextStepId == wait.FailureStepId) continue;
                int next = string.IsNullOrEmpty(wait.NextStepId) ? sequence.Steps.IndexOf(wait) + 1
                    : sequence.Steps.FindIndex(step => step?.Id == wait.NextStepId);
                string? okExit = FirstExit(next);
                string? ngExit = FirstExit(sequence.Steps.FindIndex(step => step?.Id == wait.FailureStepId));
                if (okExit != ngExit && exits.Any(e => e.Id == okExit && e.MaterialRoute != "NG")
                    && exits.Any(e => e.Id == ngExit && e.MaterialRoute == "NG")
                    && RunCauseStepResolver.PathTo(sequence, wait.Id) != null) return true;
            }
            return false;

            string? FirstExit(int index)
            {
                var visited = new HashSet<int>();
                while (index >= 0 && index < sequence.Steps.Count && visited.Add(index)
                    && sequence.Steps[index] is { } step)
                {
                    if (step.Action == SequenceStepAction.EjectUnitWorkpiece) return step.TargetId;
                    if (step.Action is SequenceStepAction.Complete or SequenceStepAction.BranchInspection
                        or SequenceStepAction.IfSignal or SequenceStepAction.Loop or SequenceStepAction.WaitVisionResult) break;
                    index = string.IsNullOrEmpty(step.NextStepId) ? index + 1 : sequence.Steps.FindIndex(s => s?.Id == step.NextStepId);
                }
                return null;
            }
        }

        // R5G8b: 컨베이어 유닛(로봇 없음)에 푸셔가 하나뿐인데 카메라 둘 이상의 NG 갈래(판정 대기 스텝의 실패 갈래)가 그 푸셔를 전진시킨다. 막지 않는 안내 줄이다.
        // 고칠 길: 푸셔를 하나 더 넣는다. 새 푸셔는 기존 푸셔의 종류 · 크기를 따르고, 컨베이어 방향(+X)으로 두 번째 카메라 60 뒤, 기존 푸셔와 같은 Y에 둔다.
        private void AddSharedNgPusherChecks(List<RunCheckItem> items)
        {
            foreach (var sequence in _sequences.Where(sequence => !string.IsNullOrEmpty(sequence.UnitId)).GroupBy(sequence => sequence.UnitId, StringComparer.Ordinal).Select(group => group.First()))
            {
                string unitId = sequence.UnitId!;
                var unitParts = _activeParts.Where(part => part.UnitId == unitId).ToList();
                if (unitParts.Any(part => part.Kind == LayoutComponentKind.Robot) || !unitParts.Any(part => part.Kind == LayoutComponentKind.Conveyor)) continue;
                var pushers = unitParts.Where(part => part.Kind == LayoutComponentKind.PneumaticCylinder && part.MountedOnComponentId is null && part.Preset is not ("gripper" or "vacuum")).ToList();
                if (pushers.Count != 1) continue;
                var pusher = pushers[0];
                if (_project.Devices.FirstOrDefault(device => device.Id == pusher.BehaviorBindingId)?.Cylinder?.ExtendCommandChannelId is not { Length: > 0 } channel) continue;
                // 판정 분기 스텝은 카메라를 지정하지 않고 유닛의 판정 전체를 가르므로, 그 NG 길이 푸셔에 닿으면 판정 대기 스텝의 카메라를 모두 센다.
                bool branchNg = sequence.Steps.Any(step => step is { Action: SequenceStepAction.BranchInspection, FailureStepId.Length: > 0 } && step.FailureStepId != step.NextStepId && NgAdvancesPusher(sequence, step.FailureStepId!, channel));
                var cameras = sequence.Steps.Where(step => step is { Action: SequenceStepAction.WaitVisionResult } && (branchNg || step is { FailureStepId.Length: > 0 } && step.FailureStepId != step.NextStepId && NgAdvancesPusher(sequence, step.FailureStepId!, channel)))
                    .Select(step => unitParts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Camera && part.BehaviorBindingId == step.TargetId))
                    .OfType<LayoutComponentDefinition>().DistinctBy(part => part.Id).OrderBy(part => part.Transform.X).ToList();
                if (cameras.Count < 2) continue;
                var proposal = new LayoutComponentDefinition
                {
                    Kind = LayoutComponentKind.PneumaticCylinder,
                    Preset = pusher.Preset,
                    UnitId = unitId,
                    Transform = new Transform2D { X = cameras[1].Transform.X + 60, Y = pusher.Transform.Y },
                    Size = new Size2D { Width = pusher.Size.Width, Height = pusher.Size.Height }
                };
                items.Add(Item("Unit.SharedNgPusher", [string.Join(" · ", cameras.Select(part => part.Name)), pusher.Name], UnitTarget(sequence),
                    [new RunCheckFix(RunCheckFixKind.AddComponent, "AddPusher", [], UnitTarget(sequence), $"pusher:{unitId}", null, proposal)],
                    $"Unit {unitId}: NG of {cameras.Count} cameras goes to the same pusher {pusher.Id}", ProjectDocumentDiagnosticSeverity.Information));
            }
        }

        // NG 갈래 시작 스텝에서 다음 스텝을 따라가며(완료 · 분기 스텝에서 멈춤) 그 채널을 켜는 스텝을 만나는지 본다.
        private static bool NgAdvancesPusher(SequenceDefinition sequence, string startId, string channel)
        {
            var steps = sequence.Steps;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            int index = steps.FindIndex(step => step?.Id == startId);
            while (index >= 0 && index < steps.Count && steps[index] is { } step && visited.Add(step.Id))
            {
                if (step.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel && step.TargetId == channel && !string.Equals(step.Parameter, "false", StringComparison.OrdinalIgnoreCase)) return true;
                if (step.Action is SequenceStepAction.Complete or SequenceStepAction.BranchInspection) return false;
                index = string.IsNullOrEmpty(step.NextStepId) ? index + 1 : steps.FindIndex(item => item?.Id == step.NextStepId);
            }

            return false;
        }

        private bool HasStep(string unitId, params SequenceStepAction[] actions) =>
            _sequences.Any(sequence => sequence.UnitId == unitId && sequence.Steps.Any(step => step is not null && actions.Contains(step.Action)));

        // 이름이 빈 유닛은 유닛 ID를 인자 하나로 넘기고, Studio(RunCheckListViewModel.ArgumentName)가 "유닛 N"으로 바꿔 보인다.
        private static string UnitName(MachineUnitDefinition unit) => string.IsNullOrWhiteSpace(unit.Name) ? unit.Id : unit.Name;

        private void AddComponentNotInSequenceChecks(List<RunCheckItem> items, SequenceDefinition sequence, UnitSequenceGenerationResult generation)
        {
            var generatedIds = generation.Steps.Select(step => step.TargetId).Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.Ordinal);
            var currentIds = sequence.Steps.Where(step => step is not null).Select(step => step.TargetId).ToHashSet(StringComparer.Ordinal);
            string unitName = _units[sequence.UnitId!].Name;
            foreach (var part in _activeParts.Where(item => item.UnitId == sequence.UnitId))
            {
                var ids = PartIds(part);
                if (!ids.Overlaps(generatedIds) || ids.Overlaps(currentIds)) continue;
                var partTarget = ComponentTarget(part.Id);
                items.Add(Item("Sequence.ComponentNotInSequence", [part.Name, unitName], partTarget,
                    [new RunCheckFix(RunCheckFixKind.RegenerateSequence, "GenerateSequence", [], UnitTarget(sequence)), GoTo("GoToComponent", partTarget)],
                    $"Component {part.Id} is used by the generated sequence but not by sequence {sequence.Id}", ProjectDocumentDiagnosticSeverity.Warning));
            }
        }

        private void AddUnusedComponentChecks(List<RunCheckItem> items, SequenceDefinition sequence, UnitSequenceGenerationResult generation)
        {
            bool showOrdinaryAdvice = sequence.UnitId is { } unitId && RecentGeneratedGraphs.Matches(_project, unitId, sequence.Steps);
            var currentIds = sequence.Steps.Where(step => step is not null)
                .SelectMany(step => new[] { step.TargetId, step.ExpectedTargetId }).OfType<string>().ToHashSet(StringComparer.Ordinal);
            foreach (var unused in generation.UnusedComponents)
            {
                if (items.Any(item => item.Code == "Unit.UnusedExit" && item.Target.Id == unused.ComponentId)) continue;
                // 사용자가 시퀀스에서 직접 쓰는 장치는 생성기가 쓰지 못했어도 쓰이지 않은 장치가 아니다.
                if (FindPart(unused.ComponentId) is { } usedPart && PartIds(usedPart).Overlaps(currentIds)) continue;
                // R5Y4: 스텝이 있는 유닛의 로봇은 이유 없는 NotGenerated 대신 AddUnusedRobotChecks가 RobotNotUsed(원인 문장 · 카메라 추가 단추)로 낸다.
                if (unused.Reason == UnitSequenceUnusedReason.NotGenerated && sequence.Steps.Count > 0 && FindPart(unused.ComponentId) is { Kind: LayoutComponentKind.Robot }) continue;
                // R5ZJ3: 푸셔 전진 스텝이 있는 유닛의 NG 배출 위치는 푸셔가 밀어 쓰므로 쓰이지 않은 위치로 보지 않는다.
                if (FindPart(unused.ComponentId) is { Kind: LayoutComponentKind.ExitPosition, MaterialRoute: "NG" } ngExit && HasPusherStep(sequence, ngExit.UnitId)) continue;
                // 같은 카메라의 Camera.Scan* 항목이 이미 있으면 한 문제를 한 줄로 낸다(고칠 값이 있는 쪽을 남긴다).
                if (unused.Reason == UnitSequenceUnusedReason.LineScanWithoutConveyor
                    && items.Any(item => item.Code.StartsWith("Camera.Scan", StringComparison.Ordinal) && item.Target is { Kind: RunCheckTargetKind.Component } scanTarget && scanTarget.Id == unused.ComponentId)) continue;
                // R5ZN1: 그 유닛의 카메라가 1대인데 첫 배출 칸 뒤 칸이라 못 쓰였고 옮길 빈 칸이 있으면, 칸 번호로 이유를 말하고 검사 칸으로 옮기는 단추를 낸다. 값이 없거나 빈 칸이 없으면 아래 기존 DownstreamOfExit 항목이다.
                // 코드를 Generator.Unused.* 밖에 두는 것은 그 묶음 행이 둘째 인자를 이유 키로 읽기 때문이다(배출 칸 번호를 못 싣는다).
                if (unused.Reason == UnitSequenceUnusedReason.DownstreamOfExit && FindPart(unused.ComponentId) is { Kind: LayoutComponentKind.Camera } lateCamera
                    && _activeParts.Count(part => part.Kind == LayoutComponentKind.Camera && part.UnitId == lateCamera.UnitId) == 1
                    && _cameraInspectionSlot?.Invoke(lateCamera) is { TargetSlot: { } moveTo } lateSlot)
                {
                    var lateTarget = ComponentTarget(lateCamera.Id);
                    items.Add(Item("Camera.AfterExitSlot", [lateCamera.Name, lateSlot.ExitSlot.ToString(CultureInfo.InvariantCulture)], lateTarget,
                        [new RunCheckFix(RunCheckFixKind.RegenerateSequence, "MoveCameraToSlot", [lateCamera.Name, moveTo.ToString(CultureInfo.InvariantCulture)], UnitTarget(sequence), lateCamera.Id), GoTo("GoToComponent", lateTarget)],
                        $"Camera {lateCamera.Id} is after the first exit slot {lateSlot.ExitSlot} of sequence {sequence.Id}", ProjectDocumentDiagnosticSeverity.Warning));
                    continue;
                }
                var target = ComponentTarget(unused.ComponentId);
                string name = FindPart(unused.ComponentId)?.Name ?? unused.ComponentId;
                var fixes = new List<RunCheckFix>();
                if (FindPart(unused.ComponentId) is { } endAxis
                    && UnitSequenceGenerator.CameraMountRepairCandidate(_activeParts, endAxis) is { } mountedCamera)
                    fixes.Add(new RunCheckFix(RunCheckFixKind.RegenerateSequence, "MountCameraOnEndAxis", [endAxis.Name, mountedCamera.Id],
                        UnitTarget(sequence), endAxis.Id));
                // R6E0: 둘째 이후 카메라도 자동 생성이 쓰므로 쓰이지 않은 카메라(생성기가 이유를 못 댄 NotGenerated)는 확정 안 쓰임이 아니다. 시퀀스 다시 만들기를 첫 단추로 둔다.
                if (unused.Reason == UnitSequenceUnusedReason.NotGenerated && FindPart(unused.ComponentId) is { Kind: LayoutComponentKind.Camera })
                    fixes.Add(new RunCheckFix(RunCheckFixKind.RegenerateSequence, "GenerateSequence", [], UnitTarget(sequence)));
                if (unused.Reason == UnitSequenceUnusedReason.NoExitPosition)
                    fixes.AddRange(generation.ProposedComponents.Select(proposal =>
                        new RunCheckFix(RunCheckFixKind.AddComponent, "AddProposedComponent", [proposal.Component.Name], UnitTarget(sequence), proposal.Key, null, proposal.Component)));
                // R5ZJ5: 로봇 이유 줄. 그 유닛에 카메라 판정이 있고 로봇 티칭 점이 2개 이상이면 시퀀스 다시 만들기를 첫 고칠 길로 둔다.
                if (unused.Reason.ToString().StartsWith("Robot", StringComparison.Ordinal) && FindPart(unused.ComponentId) is { Kind: LayoutComponentKind.Robot } robotPart
                    && _project.Devices.FirstOrDefault(device => device.Id == robotPart.BehaviorBindingId)?.Robot is { Points.Count: >= 2 })
                {
                    if (_activeParts.Any(part => part.Kind == LayoutComponentKind.Camera && part.UnitId == robotPart.UnitId))
                        fixes.Add(new RunCheckFix(RunCheckFixKind.RegenerateSequence, "AddRobotSteps", [], UnitTarget(sequence)));
                    else
                    {
                        // R5Y2: 카메라가 없어 로봇 스텝을 못 넣었다. 카메라를 넣은 뒤 시퀀스를 다시 만드는 일은 AddComponent를 받는 Studio가 맡는다.
                        var conveyor = _activeParts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Conveyor && part.UnitId == robotPart.UnitId);
                        var proposal = new LayoutComponentDefinition
                        {
                            Kind = LayoutComponentKind.Camera,
                            UnitId = robotPart.UnitId,
                            Transform = new Transform2D { X = conveyor?.Transform.X ?? 0, Y = (conveyor?.Transform.Y ?? 0) - (conveyor?.Size.Height ?? 0) / 2 - 60 },
                            Size = new Size2D { Width = 40, Height = 40 }
                        };
                        fixes.Add(new RunCheckFix(RunCheckFixKind.AddComponent, "AddCamera", [], UnitTarget(sequence), $"camera:{robotPart.UnitId}", null, proposal));
                    }
                }
                // R5ZB1: 장착 없는 일반 실린더(푸셔)는 NG 경로에 전진 · 후진 스텝이 있어야 쓰인다는 문구를 쓴다.
                string reasonCode = unused.Reason == UnitSequenceUnusedReason.CylinderNotPusher
                    && FindPart(unused.ComponentId) is { Kind: LayoutComponentKind.PneumaticCylinder, MountedOnComponentId: null, Preset: not ("gripper" or "vacuum") }
                    ? "PusherNotOnNgPath" : unused.Reason.ToString();
                // R5ZB1: [푸셔를 NG 배출에 쓰기]는 장치 속성의 [NG 배출에 쓰기](R5Z40)와 같은 동작이다. 푸셔 부품 ID는 Arguments[0]에 둔다.
                if (reasonCode == "PusherNotOnNgPath")
                    fixes.Add(new RunCheckFix(RunCheckFixKind.RegenerateSequence, "UseForNg", [unused.ComponentId], UnitTarget(sequence)));
                // R5R0: 컨베이어 · 회전 테이블이 없는 유닛에 진공 흡착 장치만 쓰이지 않은 채 있고 같은 유닛 로봇의 집기 도구가 진공 흡착이 아니면, 로봇 도구를 바꾸는 단추를 앞에 둔다.
                // 로봇이 이미 진공 흡착이면 생성기가 그 장치를 쓰인 것으로 보므로(GripToolDevice) 이 줄이 나오지 않는다.
                if (FindPart(unused.ComponentId) is { Kind: LayoutComponentKind.PneumaticCylinder, Preset: "vacuum", MountedOnComponentId: null } vacuumPart
                    && !_activeParts.Any(part => part.UnitId == vacuumPart.UnitId && part.Kind is LayoutComponentKind.Conveyor or LayoutComponentKind.RotaryStage)
                    && _activeParts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Robot && part.UnitId == vacuumPart.UnitId
                        && _project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId)?.Robot is { IsVacuum: false }) is { } toolRobot)
                {
                    reasonCode = "VacuumNotTool";
                    fixes.Insert(0, SetValue("UseVacuumTool", ComponentTarget(toolRobot.Id) with { Field = "Robot.Tool" }, "vacuum", []));
                }
                // R5J2: 로봇 · 푸셔 이유는 자기 문장이 이유를 말한다. 나머지는 이유를 끝에 덧붙이고 이유별 단추를 앞에 둔다.
                string? why = unused.Reason.ToString().StartsWith("Robot", StringComparison.Ordinal) || reasonCode is "PusherNotOnNgPath" or "VacuumNotTool" ? null : UnusedWhy(unused.Reason);
                if (!showOrdinaryAdvice && fixes.Count == 0 && why is not null
                    && unused.Reason is not (UnitSequenceUnusedReason.AxisWithoutCamera or UnitSequenceUnusedReason.LineScanWithoutConveyor))
                    continue;
                if (why == "conveyor") AddConveyorFix(fixes, sequence);
                else if (why == "matrix") fixes.Add(GoTo("GoToStepTable", UnitTarget(sequence)));
                fixes.Add(GoTo("GoToComponent", target));
                items.Add(Item($"Generator.Unused.{reasonCode}", why is null ? [name] : [name, why], target, fixes, $"Generator did not use component {unused.ComponentId}: {unused.Reason}",
                    ProjectDocumentDiagnosticSeverity.Warning));
            }
            AddUnusedRobotChecks(items, sequence, currentIds);
        }

        // R5J1 · R5J2 이유 함수: 생성기 이유를 컨베이어 · 배출 위치 · 그 밖(스텝 표) 셋으로 가른다. 문구는 RunCheck.UnusedWhy.{값}.
        internal static string UnusedWhy(UnitSequenceUnusedReason reason) => reason switch
        {
            UnitSequenceUnusedReason.NoConveyor => "conveyor",
            UnitSequenceUnusedReason.NoExitPosition => "exit",
            _ => "matrix"
        };

        private void AddConveyorFix(List<RunCheckFix> fixes, SequenceDefinition sequence)
        {
            var anchor = _activeParts.FirstOrDefault(part => part.UnitId == sequence.UnitId);
            var proposal = new LayoutComponentDefinition
            {
                Kind = LayoutComponentKind.Conveyor,
                UnitId = sequence.UnitId,
                Transform = new Transform2D { X = anchor?.Transform.X ?? 0, Y = anchor?.Transform.Y ?? 0 },
                Size = new Size2D { Width = 400, Height = 60 }
            };
            fixes.Add(new RunCheckFix(RunCheckFixKind.AddComponent, "AddProposedComponent", [], UnitTarget(sequence), $"conveyor:{sequence.UnitId}", null, proposal));
        }

        // R5Y4: 스텝이 있는 유닛에 로봇 스텝이 하나도 없으면 로봇도 쓰이지 않은 장치로 낸다(같은 Generator.Unused 경로, 생성기가 이미 이유를 낸 로봇은 건너뜀).
        private void AddUnusedRobotChecks(List<RunCheckItem> items, SequenceDefinition sequence, HashSet<string> currentIds)
        {
            if (sequence.Steps.Count == 0 || sequence.UnitId is null) return;
            var fixedJigRobot = UnitSequenceGenerator.FindGeneratedFixedJigRobot(_project, sequence.UnitId)?.Robot;
            foreach (var robot in _activeParts.Where(part => part.Kind == LayoutComponentKind.Robot && part.UnitId == sequence.UnitId))
            {
                if (robot.Id == fixedJigRobot?.Id || PartIds(robot).Overlaps(currentIds)
                    || items.Any(item => item.Code.StartsWith("Generator.Unused.", StringComparison.Ordinal) && item.Target.Id == robot.Id)) continue;
                var target = ComponentTarget(robot.Id);
                bool axisUnit = _activeParts.Any(part => part.UnitId == sequence.UnitId && part.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage);
                var fixes = new List<RunCheckFix>();
                string code, miss = string.Empty;
                if (axisUnit)
                {
                    code = "RobotNotUsedAxis";
                    fixes.Add(GoTo("GoToStepTable", UnitTarget(sequence)));
                }
                else
                {
                    code = "RobotNotUsed";
                    int points = _project.Devices.FirstOrDefault(device => device.Id == robot.BehaviorBindingId)?.Robot?.Points.Count ?? 0;
                    miss = !_activeParts.Any(part => part.Kind == LayoutComponentKind.Camera && part.UnitId == robot.UnitId) ? "robotNoCamera" : points < 2 ? "robotFewPoints" : "robotJigOff";
                    if (miss == "robotNoCamera") AddCameraFix(fixes, sequence, robot);
                }
                fixes.Add(GoTo("GoToComponent", target));
                items.Add(Item($"Generator.Unused.{code}", axisUnit ? [robot.Name] : [robot.Name, miss], target, fixes, $"Robot {robot.Id} has no step in sequence {sequence.Id}", ProjectDocumentDiagnosticSeverity.Warning));
            }
        }

        private void AddCameraFix(List<RunCheckFix> fixes, SequenceDefinition sequence, LayoutComponentDefinition robotPart)
        {
            var conveyor = _activeParts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Conveyor && part.UnitId == robotPart.UnitId);
            var proposal = new LayoutComponentDefinition
            {
                Kind = LayoutComponentKind.Camera,
                UnitId = robotPart.UnitId,
                Transform = new Transform2D { X = conveyor?.Transform.X ?? 0, Y = (conveyor?.Transform.Y ?? 0) - (conveyor?.Size.Height ?? 0) / 2 - 60 },
                Size = new Size2D { Width = 40, Height = 40 }
            };
            fixes.Add(new RunCheckFix(RunCheckFixKind.AddComponent, "AddCamera", [], UnitTarget(sequence), $"camera:{robotPart.UnitId}", null, proposal));
        }

        // 런타임과 같은 역할 판정으로 일반 실린더의 전진을 NG 배출 사용으로 오인하지 않는다.
        private bool HasPusherStep(SequenceDefinition sequence, string? unitId) => unitId is not null && _activeParts
            .Where(part => part.UnitId == unitId)
            .Select(part => MachineProjectRuntimeCompiler.CreateUnitMaterialPusherConfiguration(_project, part, _activeParts))
            .OfType<Workpieces.UnitMaterialPusherConfiguration>()
            .Where(pusher => pusher.DeclaredExitIds is null)
            .Any(pusher => sequence.Steps.Any(step => step is not null && step.Action is SequenceStepAction.SetSignal or SequenceStepAction.SetChannel
                && step.TargetId == pusher.ExtendChannelId && !string.Equals(step.Parameter, "false", StringComparison.OrdinalIgnoreCase)));

        // I(P): 부품 ID, 장치 ID, 그 장치가 가진 채널 ID. 생성 스텝 · 현재 스텝의 TargetId와 겹침을 본다.
        private HashSet<string> PartIds(LayoutComponentDefinition part)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal) { part.Id };
            if (string.IsNullOrEmpty(part.BehaviorBindingId)) return ids;
            ids.Add(part.BehaviorBindingId);
            var device = _project.Devices.FirstOrDefault(item => item.Id == part.BehaviorBindingId);
            string?[] channels = [device?.Sensor?.OutputChannelId, device?.Cylinder?.ExtendCommandChannelId, device?.Cylinder?.ExtendedSensorChannelId,
                device?.Cylinder?.RetractedSensorChannelId, device?.Conveyor?.RunCommandChannelId, device?.Conveyor?.ReverseCommandChannelId];
            foreach (var channel in channels.Where(id => !string.IsNullOrEmpty(id))) ids.Add(channel!);
            // 역할 실습 R1(웨이퍼, 2026-12-06): 로봇 스텝은 점 이동 · 도착 · 그리퍼 채널을 대상으로 한다. 이 채널을 빼면 손으로 넣은 로봇 스텝이 있어도
            // "자동 생성한 스텝에 쓰이지 않은 장치"로 남았다. 장치가 가진 채널(로봇 점 · 그리퍼 · I/O 블록 등)을 모두 그 장치의 대상으로 센다.
            if (device is not null)
            {
                foreach (var channel in (device.ChannelIds ?? []).Where(id => !string.IsNullOrEmpty(id))) ids.Add(channel);
                if (device.Robot is { } robot)
                    foreach (var channel in robot.Points.Select(point => point.MoveCommandChannelId).Concat([robot.GripCommandChannelId, robot.InPositionChannelId, robot.GrippedChannelId])
                                 .Where(id => !string.IsNullOrEmpty(id))) ids.Add(channel);
            }
            return ids;
        }

        private UnitSequenceGenerationResult? Generated(string unitId)
        {
            if (!_generated.TryGetValue(unitId, out var result))
                _generated[unitId] = result = _units.ContainsKey(unitId) && !_layoutInvalid ? TryGenerate(unitId) : null;
            return result;
        }

        private UnitSequenceGenerationResult? TryGenerate(string unitId)
        {
            try
            {
                return UnitSequenceGenerator.Generate(_project, unitId);
            }
            // 생성기가 이 프로젝트를 해석하지 못하면 생성 기반 제안만 뺀다(오류 항목은 컴파일 결과가 낸다).
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or KeyNotFoundException)
            {
                return null;
            }
        }

        private LayoutComponentDefinition? FindPart(string id) => _allParts.FirstOrDefault(part => part.Id == id);

        private static RunCheckTarget ComponentTarget(string id) => new(RunCheckTargetKind.Component, id);

        private static RunCheckTarget UnitTarget(SequenceDefinition sequence) => new(RunCheckTargetKind.Unit, sequence.UnitId ?? sequence.Id, sequence.Id);

        private static RunCheckTarget StepTarget(SequenceDefinition sequence, SequenceStepDefinition step, string field) => new(RunCheckTargetKind.Step, step.Id, sequence.Id, field);

        private static string StepName(SequenceDefinition? sequence, SequenceStepDefinition step) => StepText(sequence, step);

        private static RunCheckFix GoTo(string code, RunCheckTarget target) => new(RunCheckFixKind.GoToTarget, code, [], target);

        private static RunCheckFix SetValue(string code, RunCheckTarget target, string value, IReadOnlyList<string> arguments, string? acceptedRange = null) =>
            new(RunCheckFixKind.SetValue, code, arguments, target, value, acceptedRange);

        private static RunCheckItem Item(string code, IReadOnlyList<string> arguments, RunCheckTarget target, IReadOnlyList<RunCheckFix> fixes, string detail,
            ProjectDocumentDiagnosticSeverity severity = ProjectDocumentDiagnosticSeverity.Error) => new(code, severity, arguments, target, fixes, detail);

        private static bool TryParseNumber(string text, out double value) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

        private static double Clamp(double value, double? min, double? max) => min is not null && value < min ? min.Value : max is not null && value > max ? max.Value : value;

        private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

        private static string Seconds(int milliseconds) => Format(milliseconds / 1000d);
    }

    internal static IReadOnlyList<RunCheckFix> AxisTargetFixes(MachineProjectDocument project, SequenceDefinition sequence, SequenceStepDefinition step)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(step);
        return new Scope(project).AxisTargetFixes(sequence, step);
    }
}
