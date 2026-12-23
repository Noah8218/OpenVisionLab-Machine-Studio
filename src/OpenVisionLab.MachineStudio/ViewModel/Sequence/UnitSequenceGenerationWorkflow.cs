using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>병합 결과 수(spec5 c3KeepNote): 고친 값 · 손으로 넣은 스텝 · 새 시퀀스와 같아 뺀 스텝. HadBaseline = 직전 자동 생성 기준선이 있었는가.</summary>
internal sealed record UnitMergeKeep(int Edits, int Manual, int Dropped, bool HadBaseline, int RetainedRobotSteps = 0);

/// <summary>ChangedUnitIds: 시퀀스나 생성 상태를 실제로 쓴 유닛. Notices: 바뀐 유닛의 첫 줄들 뒤에 상세 줄(건너뜀 포함)을 이은 알림.
/// FixAddKind: 넣지 못한 장치의 고칠 단추가 넣을 장치 종류(spec5:921 R5J1 · R5V11). 알림 단추가 하나뿐이라 컨베이어 없음 → 배출 위치 없음 → 카메라 없음 순으로 첫 이유 하나만 담는다(shortcut: 이유별 단추 · [장치별 스텝 표로]는 없음).
/// Merges: 시퀀스를 쓴 유닛별 병합 수(알림 문구 c3KeepNote용).
/// ClippedUnitId · ClippedNotice: 촬영 위치가 축 범위 밖으로 잘렸고 격자를 옮기면 잘림이 없어지는 유닛과 그 알림 줄(spec5:1116 R5Z10 [축 범위 안으로 격자 옮기기]). 없으면 null(shortcut: 유닛 하나만 담는다).
/// GuidanceFix: 안내 문장의 지시를 하는 고칠 단추(spec5:1795 R5ZM0). FixAddKind · Clipped 단추가 없을 때만 채운다(알림 단추가 하나뿐이라 그쪽이 먼저). 첫 유닛 하나만 담는다.
/// UnusedHeadline: 쓰이지 않은 장치 전체(바뀐 유닛 모두)를 "시퀀스 자동 생성이 스텝을 만들지 못한 장치 n개: 이름 · 태그 — 이유, …" + 고칠 곳 안내 한 줄로 모은 글(spec5:1517 R5ZP2, 역할 실습 R1에서 이유 · 고칠 곳 추가). 쓰이지 않은 장치가 없으면 null. 위 고칠 단추가 없을 때 알림이 이 줄만 본문에 둔다.</summary>
internal sealed record UnitSequenceGenerationOutcome(IReadOnlyList<string> ChangedUnitIds, IReadOnlyList<string> Notices, LayoutComponentKind? FixAddKind = null, IReadOnlyDictionary<string, UnitMergeKeep>? Merges = null, string? ClippedUnitId = null, string? ClippedNotice = null, UnitGuidanceFix? GuidanceFix = null, string? UnusedHeadline = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? DuplicateStepIds = null,
    IReadOnlyDictionary<string, string>? RejectedUnits = null)
{
    public DeviceStepMatrixTarget? UnusedTarget { get; init; }
    public string? CameraFixUnitId { get; init; }
    public IReadOnlyList<UnitSequencePlacementNotice> PlacementNotices { get; init; } = [];
    public bool ExplicitGenerationSucceeded { get; init; }

    /// <summary>다시 만든 유닛 → 남지만 연결이 바뀐 사용자 스텝 표시 글("번호 이름", 다시 만들기 전 순서). 확인 창이 보인다.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> RelinkedManualSteps { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
}

/// <summary>R5ZM0 고칠 단추 종류: 카메라 넣기 · 투입 위치를 테이블 밖에 넣기 · NG 배출 위치 넣기 · 시야 밖 카메라 위치 고치기(R5Z61 · R6B10).
/// ConfirmRegenerate: 저절로 다시 만들면 사용자 스텝이 바뀌어 쓰지 않은 유닛을 확인 창(바뀌는 스텝 표시)을 거쳐 다시 만든다.</summary>
internal enum UnitGuidanceFixKind { Camera, FeedOutside, NgExit, CameraView, CameraMountEnd, ConfirmRegenerate }

internal sealed record UnitSequencePlacementNotice(string UnitId, string ComponentId, string Text);

/// <summary>R5Z61 · R6B10 시야 고치기: 카메라 위치 X를 제품 자리 X로(NewX), 제품 자리 Y가 시야 세로 밖이면 시야 중심 Y(Geometry.CenterY)만 제품 자리 Y로(NewCenterY, 카메라 위치 Y는 R5Z63대로 그대로). 바꿀 Y가 없으면 NewCenterY는 null.</summary>
internal sealed record CameraViewFixPlan(string CameraId, string CameraName, double OldX, double NewX, double? NewCenterY)
{
    /// <summary>X는 그대로이고 시야 중심 Y만 옮기는 경우(단추 문구가 Y 쪽 키를 쓴다).</summary>
    public bool YOnly => NewCenterY is not null && Math.Abs(NewX - OldX) < 0.05;
}

/// <summary>R5ZM0: 단추를 달 안내 하나. Notice = 알림에 싣는 지시 문장 조각(" · "로 나눈 조각 중 해당 문장이 든 것). View = CameraView 단추가 쓸 계산 값(다른 종류는 null).</summary>
internal sealed record UnitGuidanceFix(UnitGuidanceFixKind Kind, string UnitId, string Notice, CameraViewFixPlan? View = null,
    string? MountAxisId = null, string? MountCameraId = null, string? MountAxisName = null);

/// <summary>UnitNames: 바뀔 유닛 이름(없으면 누른 유닛). RemovedStepNames: 다시 만들 때 지워질 기존 스텝 이름(기존 순서).</summary>
internal sealed record UnitSequenceGenerationPreview(string UnitNames, IReadOnlyList<string> RemovedStepNames)
{
    public int UnchangedCount { get; init; }
    public IReadOnlyList<string> AddedStepNames { get; init; } = [];
    public int AddedCount => AddedStepNames.Count;
    public IReadOnlyList<string> ChangedStepNames { get; init; } = [];
    public IReadOnlyList<string> RouteChanges { get; init; } = [];
    public int DuplicateStepCount { get; init; }
    public int RetainedRobotSteps { get; init; }
    public bool TableWithoutNgBranch { get; init; }
    public string? RejectionNotice { get; init; }
    public bool AddedNgBox { get; init; }
    public SequenceValueReview? ValueReview { get; init; }

    /// <summary>다시 만들어도 남지만 연결(다음 · 실패 갈래)이 바뀌는 사용자 스텝("번호 이름"). 확인 창에 이름을 보인다.</summary>
    public IReadOnlyList<string> RelinkedManualStepNames { get; init; } = [];

    /// <summary>새 시퀀스와 같은 일이라 빼는 사용자 스텝("번호 이름", R5ZL1).</summary>
    public IReadOnlyList<string> DuplicateStepNames { get; init; } = [];
}

/// <summary>
/// 역할: 유닛 시퀀스 자동 생성 결과를 프로젝트 문서에 적용한다(화면 · 창 · 실행 취소 기록은 모른다).
/// 흐름: 대상 유닛 선정 → 재료 흐름 데이터 맞춤 → UnitSequenceGenerator.Regenerate → NG 배출 박스 추가 후 재생성 → 바뀐 때만 시퀀스 · 생성 상태 쓰기 → 알림 줄 작성.
/// 상태: 없음(static). 입력 프로젝트 문서의 시퀀스 · 유닛 생성 상태 · 재료 흐름 · 배치 부품만 고친다.
/// 연관 클래스:
/// - UnitSequenceGenerator: 순수 생성 · 병합을 맡고 이 클래스는 결과를 쓰기만 한다.
/// - LayoutComponentAuthoringService: 제안된 NG 배출 박스를 배치에 넣는다.
/// - LayoutAuthoringHistoryViewModel: 확정 때 이 클래스를 불러 실행 취소 기록 한 건으로 묶는다.
/// </summary>
internal static class UnitSequenceGenerationWorkflow
{
    private const double ConveyorMatchMargin = 40;

    /// <param name="explicitUnitId">사용자가 누른 유닛(없으면 null). 그 밖에 SequenceGeneration.Enabled인 유닛 전부를 다시 만든다.</param>
    /// <param name="skipUnit">true를 돌려주는 유닛은 건너뛰고 알림만 남긴다.</param>
    public static UnitSequenceGenerationOutcome Apply(MachineProjectDocument project, string? explicitUnitId, Func<string, bool>? skipUnit = null,
        string? automaticUnitId = null, LayoutComponentDefinition? firstAxis = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var merges = new Dictionary<string, UnitMergeKeep>();
        var duplicateStepIds = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var relinkedManualSteps = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var rejectedUnits = new Dictionary<string, string>(StringComparer.Ordinal);
        var units = project.Stations.SelectMany(station => station.Units).ToList();
        var targets = new List<MachineUnitDefinition>();
        if (explicitUnitId is not null && units.FirstOrDefault(unit => unit.Id == explicitUnitId) is { } explicitUnit) targets.Add(explicitUnit);
        targets.AddRange(units.Where(unit => unit.SequenceGeneration?.Enabled == true && !targets.Contains(unit)
            && (automaticUnitId is null || unit.Id == automaticUnitId)));

        var changedIds = new List<string>();
        var headlines = new List<string>();
        var details = new List<string>();
        var placements = new List<UnitSequencePlacementNotice>();
        var fixKinds = new HashSet<LayoutComponentKind>();
        var unusedNames = new List<string>();
        DeviceStepMatrixTarget? unusedTarget = null;
        string? cameraFixUnitId = null;
        string? clippedUnitId = null, clippedNotice = null;
        UnitGuidanceFix? guidance = null;
        bool explicitGenerationSucceeded = false;
        foreach (var unit in targets)
        {
            if (skipUnit?.Invoke(unit.Id) == true)
            {
                details.Add(Format("SequenceGeneration.SkippedDraft", unit.Name));
                continue;
            }

            var previousState = unit.SequenceGeneration;
            // 사용자가 누른 유닛(확인 창을 거친 다시 만들기)이 아니면 장치 추가 · 값 고치기 뒤 저절로 다시 만드는 것이다.
            // 이때는 사용자 스텝(직전 생성 기준선에 없는 스텝)과 사용자가 바꾼 연결을 지우거나 바꾸지 않는다(G 3장 1번 · I 3장 2번).
            bool keepManualSteps = unit.Id != explicitUnitId;
            bool IsRejected(UnitSequenceRegenerationResult candidate)
            {
                if (keepManualSteps && candidate.Merge.ChangedManualStepIds is { Count: > 0 } changed)
                {
                    unit.SequenceGeneration = previousState;
                    string held = Format("SequenceGeneration.KeptManualNotRegenerated", unit.Name, changed.Count, StepLabels(project, unit.Id, changed));
                    rejectedUnits[unit.Id] = held;
                    details.Add(held);
                    if (RefreshUneditedDelays(project, unit, candidate.Generation.Steps) is > 0 and var refreshed)
                    {
                        details.Add(Format("SequenceGeneration.DelaysRefreshed", unit.Name, refreshed));
                        if (!changedIds.Contains(unit.Id)) changedIds.Add(unit.Id);
                    }
                    // 알림 단추는 하나라 이 안내를 앞세운다: 누르면 바뀌는 스텝을 보이는 다시 만들기 확인 창을 연다.
                    if (guidance?.Kind != UnitGuidanceFixKind.ConfirmRegenerate) guidance = new UnitGuidanceFix(UnitGuidanceFixKind.ConfirmRegenerate, unit.Id, held);
                    return true;
                }
                if (candidate.Merge.UnresolvedManualTransitions is not { Count: > 0 } conflicts) return false;
                unit.SequenceGeneration = previousState;
                var issue = conflicts[0];
                string message = ManualTransitionConflictText(project, unit, issue);
                rejectedUnits[unit.Id] = message;
                details.Add(message);
                if (RefreshUneditedDelays(project, unit, candidate.Generation.Steps) is > 0 and var refreshedDelays)
                {
                    details.Add(Format("SequenceGeneration.DelaysRefreshed", unit.Name, refreshedDelays));
                    if (!changedIds.Contains(unit.Id)) changedIds.Add(unit.Id);
                }
                return true;
            }
            var preflight = UnitSequenceGenerator.Regenerate(project, unit.Id, StepName, keepManualSteps);
            if (IsRejected(preflight)) continue;
            var unitNotices = new List<string>();
            var ownedMarkers = unit.Id == explicitUnitId ? FindUneditedPlaceMarkers(project, unit) : [];
            var createdMarkers = new List<UnitSequenceCreatedComponentDefinition>();
            FitMaterialData(project, unit, unitNotices);
            PrepareFixedJigRobot(project, unit, unitNotices, createdMarkers);
            var previousStateJson = JsonSerializer.Serialize(previousState);
            var result = UnitSequenceGenerator.Regenerate(project, unit.Id, StepName, keepManualSteps);
            if (IsRejected(result)) continue;
            var proposals = result.Generation.ProposedComponents;
            if (proposals.Count > 0)
            {
                result = AddProposedComponents(project, unit, previousState, result, unitNotices, keepManualSteps);
            }

            // R5C1 · R6A6: 로봇 이재 라인이면 NG 놓기 위치 · 자리와 OK 배출구를 채운 뒤 다시 만든다(OK 배출구가 새 스텝을 만들기 때문).
            bool robotPartsAdded = AddRobotLineParts(project, unit, result.Steps, unitNotices);
            if (robotPartsAdded)
            {
                unit.SequenceGeneration = new UnitSequenceGenerationDefinition { Enabled = true, Baseline = previousState?.Baseline ?? [], CreatedComponents = result.State.CreatedComponents, InspectBeforeRobotPick = result.State.InspectBeforeRobotPick };
                result = UnitSequenceGenerator.Regenerate(project, unit.Id, StepName, keepManualSteps);
            }
            if (IsRejected(result)) continue;

            // R5ZB0: 생성기가 정한 로봇 P1 · P2 티칭 점 자리를 프로젝트에 쓴다(점이 이미 맞으면 비어 있다).
            bool pointsEdited = false;
            foreach (var edit in result.Generation.PointEdits ?? [])
            {
                var point = project.Devices.FirstOrDefault(device => device.Id == edit.DeviceId)?.Robot?.Points.FirstOrDefault(item => item.Id == edit.PointId);
                if (point is null) continue;
                (point.X, point.Y) = (edit.X, edit.Y);
                pointsEdited = true;
            }

            // R5ZG4 · R5ZR2: 생성기가 정한 트레이 투입 위치 · NG 경로 푸셔 자리를 부품에 쓴다(이미 맞으면 비어 있다). 같은 편집이라 Ctrl+Z 한 번에 시퀀스와 함께 돌아간다.
            foreach (var move in result.Generation.ComponentMoves ?? [])
            {
                var part = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(item => item.Id == move.ComponentId);
                if (part is null) continue;
                (part.Transform.X, part.Transform.Y) = (move.X, move.Y);
                pointsEdited = true;
            }

            // R5ZS1: 생성기가 정한 지그 스캔 카메라 시야 가로를 장치에 쓴다. 같은 편집이라 Ctrl+Z 한 번에 시퀀스와 함께 돌아간다.
            foreach (var edit in result.Generation.CameraFovEdits ?? [])
            {
                var camera = project.Devices.FirstOrDefault(device => device.Id == edit.DeviceId)?.Camera;
                if (camera?.Geometry is null) continue;
                camera.Geometry = camera.Geometry with { FieldOfViewWidth = edit.NewWidth };
                pointsEdited = true;
            }

            // 부족 항목이 있으면 만든 스텝이 실행 중 판정 불일치로 실패하므로 시퀀스 · 생성 상태를 쓰지 않는다(위의 D6 맞춤과 제안 부품 추가는 이미 한 일이다).
            if (result.Generation.Shortages.Count > 0)
            {
                var ngMissing = Format("SequenceGeneration.NgExitMissing", unit.Name);
                details.Add(ngMissing);
                guidance ??= new UnitGuidanceFix(UnitGuidanceFixKind.NgExit, unit.Id, ngMissing.Split(" · ")[0]); // 뒤 조각은 "…넣으세요" 지시라 단추가 대신한다
                details.AddRange(unitNotices);
                continue;
            }

            if (unit.Id == explicitUnitId && !ReferenceEquals(result.State, unit.SequenceGeneration)) explicitGenerationSucceeded = true;

            // spec5 R6A0: 점이 다 정해진 뒤 카메라 기둥이 로봇 팔 경로와 겹치면 카메라 Y만 비킨다(같은 편집이라 Ctrl+Z 한 번).
            foreach (var layout in project.Layouts)
            {
                foreach (var shift in LibraryAutoPlacement.AvoidArmPillars(layout, project, unit.Id))
                {
                    // 카메라 부품 ID 대신 "이름 · 화면 태그"(사용자 지시 2026-12-03). 알림 [열기]는 placements의 부품 ID로 찾는다.
                    var notice = Format("R6A0.CameraMoved", StageLabel(project, DeviceDisplayTag.ForLayout(project, layout), shift.Id), Mm(shift.From), Mm(shift.To));
                    unitNotices.Add(notice);
                    placements.Add(new(unit.Id, shift.Id, notice));
                    pointsEdited = true;
                }
            }

            var existing = project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unit.Id);
            if (firstAxis?.UnitId == unit.Id && firstAxis is not null && previousState is null && existing is null)
            {
                var first = new SequenceDefinition { UnitId = unit.Id, Steps = result.Steps.ToList() };
                if (TeachingMoveConnection.TryInsertHome(project, firstAxis.Id, first, Format("Teaching.MoveTitle", firstAxis.Name)))
                    result = result with { Steps = first.Steps };
            }
            result.State.CreatedComponents.AddRange(createdMarkers);
            var removedMarkers = RemoveUnusedTablePlaceMarkers(project, unit, existing, result, ownedMarkers);
            foreach (var marker in removedMarkers)
            {
                var notice = Format("R5ZR0.PlaceMarkerRemoved", marker.Name);
                unitNotices.Add(notice);
                placements.Add(new(unit.Id, marker.Id, notice));
            }
            var unusedComponents = removedMarkers.Count == 0 ? result.Generation.UnusedComponents
                : result.Generation.UnusedComponents.Where(item => !removedMarkers.Any(marker => marker.Id == item.ComponentId)).ToArray();
            bool tableWithoutNgBranch = TableWithoutNgBranch(project, unit.Id, result.Steps);
            var activeParts = (project.Layouts.FirstOrDefault(layout => layout.Id == project.Simulation.ActiveLayoutId)
                ?? project.Layouts.FirstOrDefault())?.Components;
            if (activeParts is not null && unusedComponents.Any(item => item.Reason == UnitSequenceUnusedReason.AxisWithoutCamera))
                unusedComponents = unusedComponents.Where(item => item.Reason != UnitSequenceUnusedReason.AxisWithoutCamera
                    || !result.Steps.Any(step => step.Action == SequenceStepAction.MoveAxis
                        && step.TargetId == activeParts.FirstOrDefault(part => part.Id == item.ComponentId)?.BehaviorBindingId)).ToArray();
            if (guidance is null && activeParts is not null)
            {
                foreach (var unused in unusedComponents)
                {
                    if (activeParts.FirstOrDefault(part => part.Id == unused.ComponentId) is not { } axis
                        || UnitSequenceGenerator.CameraMountRepairCandidate(activeParts, axis) is not { } camera) continue;
                    guidance = new(UnitGuidanceFixKind.CameraMountEnd, unit.Id,
                        Format("SequenceGeneration.CameraMountEnd", camera.Name, axis.Name), MountAxisId: axis.Id,
                        MountCameraId: camera.Id, MountAxisName: axis.Name);
                    break;
                }
            }
            foreach (var warning in result.Generation.Warnings.Where(item => item.Kind == UnitSequenceWarningKind.AxisTargetClipped))
            {
                var clipLine = Format("SequenceGeneration.AxisTargetClipped", StageName(project, warning.ComponentId), Mm(warning.Requested), Mm(warning.Minimum), Mm(warning.Maximum));
                details.Add(clipLine);
                if (clippedUnitId is null && FitClippedGrid(project, unit.Id) is not null) (clippedUnitId, clippedNotice) = (unit.Id, clipLine);
            }
            foreach (var group in result.Generation.Warnings.Where(item => item.Kind == UnitSequenceWarningKind.AxisTargetClipped)
                         .GroupBy(item => (item.ComponentId, item.Applied, item.Minimum, item.Maximum)).Where(group => group.Count() > 1))
                details.Add(Format("SequenceGeneration.AxisTargetsCollapsed", StageName(project, group.Key.ComponentId), group.Count(),
                    Mm(group.Key.Minimum), Mm(group.Key.Maximum), Mm(group.Key.Applied)));
            if (proposals.Count == 0 && !robotPartsAdded && !pointsEdited && removedMarkers.Count == 0
                && JsonSerializer.Serialize(existing?.Steps ?? []) == JsonSerializer.Serialize(result.Steps)
                && previousStateJson == JsonSerializer.Serialize(result.State))
            {
                // 스텝은 그대로여도 D6 맞춤으로 프로젝트가 바뀌었으면 바뀐 유닛으로 알린다(저장 안 된 변경 표시 · 화면 다시 읽기).
                if (unitNotices.Count > 0)
                {
                    changedIds.Add(unit.Id);
                    details.AddRange(unitNotices);
                }

                // spec5:934 R5ZJ5: 스텝이 그대로여도 로봇 스텝이 없는 이유는 다시 알린다.
                details.AddRange(RobotReasonLines(project, result));
                if (tableWithoutNgBranch) details.Add(Format("Layout.Library.C3TableNoBranch"));
                continue;
            }

            // 알림의 스텝 수는 단계 탭 "2. 시퀀스 편집 (n)"과 같게 끝 표식(Complete)을 세지 않는다(시안도 끝은 스텝이 아니다).
            var namesBefore = existing?.Steps.Where(step => step.Action != SequenceStepAction.Complete).Select(step => step.Name).ToList() ?? [];
            // 아래 NG 경로 없음 안내는 이번 생성에서 새로 생긴 때만 단다(이미 있던 상태면 다시 만들 때마다 알림을 가로채지 않는다).
            bool noNgPathBefore = RunCheckItemBuilder.NoNgPathOkExit(project, unit.Id) is not null;
            // 확인 창(Preview)이 보일 "연결이 바뀌는 사용자 스텝": 남지만 연결이 바뀌는 것만(지워지는 스텝은 기존 지울 스텝 줄이 보인다). 번호는 쓰기 전 순서다.
            if (result.Merge.RelinkedManualStepIds.Count > 0) relinkedManualSteps[unit.Id] = StepLabelList(project, unit.Id, result.Merge.RelinkedManualStepIds);
            Write(project, unit, existing, result);
            changedIds.Add(unit.Id);
            merges[unit.Id] = new UnitMergeKeep(result.Merge.EditedFieldCount, result.Merge.ManualStepCount, result.Merge.DroppedDuplicateStepIds.Count,
                previousState?.Baseline is { Count: > 0 }, result.RetainedRobotSteps);
            if (result.Merge.DroppedDuplicateStepIds.Count > 0) duplicateStepIds[unit.Id] = result.Merge.DroppedDuplicateStepIds;
            bool firstGeneration = previousState is null && unit.Id == explicitUnitId;
            var namesAfter = result.Steps.Where(step => step.Action != SequenceStepAction.Complete).Select(step => step.Name).ToList();
            var headline = firstGeneration
                ? Format("SequenceGeneration.Generated", unit.Name, namesAfter.Count)
                : Format("SequenceGeneration.Regenerated", unit.Name);
            // spec5:1107 R5A0: 다시 만든 알림에만 스텝 수 · 이름 변화를 붙인다(첫 생성은 그대로).
            string stepChangeLines = string.Empty;
            if (!firstGeneration) headline += StepChange(namesBefore, namesAfter, out stepChangeLines);
            if (result.Merge.EditedFieldCount > 0) headline += " · " + Format("SequenceGeneration.KeptEdits", result.Merge.EditedFieldCount);
            if (result.Merge.ManualStepCount > 0) headline += " · " + Format("SequenceGeneration.KeptManual", result.Merge.ManualStepCount);
            if (result.Merge.DroppedDuplicateStepIds.Count > 0) headline += " · " + Format("R5ZL1.Dropped", result.Merge.DroppedDuplicateStepIds.Count);
            if (tableWithoutNgBranch) headline += " · " + Format("Layout.Library.C3TableNoBranch");
            // spec5:921 R5J1: 스텝이 가리키지 않는 장치가 있으면 첫 줄 끝에 개수 · 이름 (ID) — 이유를 붙인다(고칠 단추는 FixAddKind로 알림 쪽이 단다).
            if (unusedComponents.Count > 0)
            {
                var unitParts = project.Layouts.SelectMany(layout => layout.Components).Where(part => part.UnitId == unit.Id).ToList();
                var reasonKeys = unusedComponents.Select(unused => UnusedReasonKey(unitParts, unused)).ToList();
                // 부품 ID 대신 "이름 · 화면 태그"(사용자 지시 2026-12-03). [열기]는 UnusedTarget이 부품 ID를 따로 들고 있어 그대로 동작한다.
                var tags = DeviceDisplayTag.ForLayout(project, ScreenNames.ActiveLayout(project));
                var items = unusedComponents.Select((unused, index) => Format("R5J1.Item", StageLabel(project, tags, unused.ComponentId), Format(reasonKeys[index]))).ToList();
                headline += " · " + Format("R5J1.Suffix", unusedComponents.Count, string.Join(", ", items));
                // R5ZP2 접힌 알림 한 줄에도 이유를 싣는다(역할 실습 R1: "넣지 못한 장치 1개: 로봇"만으로는 무엇이 왜 빠졌는지 알 수 없었다).
                unusedNames.AddRange(items);
                unusedTarget ??= new DeviceStepMatrixTarget(unit.Id, unusedComponents[0].ComponentId);
                if (reasonKeys.Contains("R5J1.Reason.NoConveyor")) fixKinds.Add(LayoutComponentKind.Conveyor);
                if (reasonKeys.Contains("R5J1.Reason.NoExitPosition")) fixKinds.Add(LayoutComponentKind.ExitPosition);
                if (reasonKeys.Contains("R5V11.Reason"))
                {
                    fixKinds.Add(LayoutComponentKind.Camera);
                    cameraFixUnitId ??= unit.Id;
                }
            }

            headlines.Add(headline + stepChangeLines);

            details.AddRange(unitNotices);
            if (unusedComponents.Count > 0) details.Add(Format("SequenceGeneration.Unused", unusedComponents.Count));
            // 라인 F 점검(RunCheck.Generator.Unused.*)과 같은 문구: 로봇 이재 조건이 안 맞는 장치마다 무엇을 더하면 되는지 한 줄.
            details.AddRange(RobotReasonLines(project, result));
            // 생성기 알림 인수 중 배치 부품 ID(푸셔 · 로봇 · 테이블 · 배출 위치 등)는 화면 글에서 "이름 · 화면 태그"로 바꾼다(사용자 지시 2026-12-03).
            // 원래 인수(note.Arguments)는 [열기] 대상 · 고치기 계산에 그대로 쓴다.
            var noteTags = DeviceDisplayTag.ForLayout(project, ScreenNames.ActiveLayout(project));
            var partIds = project.Layouts.SelectMany(layout => layout.Components).Select(part => part.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var note in result.Generation.Notes ?? [])
            {
                var noteText = Format(note.Key, [.. note.Arguments.Select(argument => partIds.Contains(argument) ? StageLabel(project, noteTags, argument) : argument)]);
                details.Add(noteText);
                if (note.Key is "R5ZR2.PusherMoved" or "R5ZR0.DefaultPlaceTable") placements.Add(new(unit.Id, note.Arguments[0], noteText));
                guidance ??= GuidanceOf(project, unit, note.Key, noteText, note.Arguments);
            }
            // 시안 R350 ④(H:24010~24019): 이번 생성으로 판정은 하는데 NG로 갈 길(판정 분기 · NG 배출 위치 · 푸셔)이 없는 컨베이어 유닛이 되면(카메라를 넣은 때 등)
            // 알림 본문을 그 이유로 하고 [NG 배출 위치 넣기]를 단다. 준비 점검 Unit.NoNgPath와 같은 조건 · 문구라 왼쪽 ⚠ 개수 · 시작 전 확인 창과 같은 내용이다.
            if (guidance is null && !noNgPathBefore && RunCheckItemBuilder.NoNgPathOkExit(project, unit.Id) is { } ngGoesTo)
                guidance = new UnitGuidanceFix(UnitGuidanceFixKind.NgExit, unit.Id, Format("RunCheck.Unit.NoNgPath", ngGoesTo.Name));
            bool sendsToNextUnit = units.Any(other => other.ReceiveFromUnitId == unit.Id);
            if (sendsToNextUnit && result.Steps.All(step => step.Action != SequenceStepAction.TransferUnitWorkpiece)) details.Add(Format("SequenceGeneration.TransferMissing", unit.Name));
        }

        var fixKind = fixKinds.Contains(LayoutComponentKind.Conveyor) ? LayoutComponentKind.Conveyor
            : fixKinds.Contains(LayoutComponentKind.ExitPosition) ? LayoutComponentKind.ExitPosition
            : fixKinds.Contains(LayoutComponentKind.Camera) ? LayoutComponentKind.Camera : (LayoutComponentKind?)null;
        return new UnitSequenceGenerationOutcome(changedIds, [.. headlines, .. details], fixKind, merges, clippedUnitId, clippedNotice, ResolveGuidance(guidance, fixKind, clippedUnitId),
            unusedNames.Count > 0 ? Format("R5J1.Collapsed", unusedNames.Count, string.Join(", ", unusedNames), OpenVisionLanguageService.T("RunCheck.Fix.GoToStepTable")) : null, duplicateStepIds, rejectedUnits)
        {
            UnusedTarget = unusedTarget,
            CameraFixUnitId = fixKind == LayoutComponentKind.Camera ? cameraFixUnitId : null,
            PlacementNotices = placements,
            RelinkedManualSteps = relinkedManualSteps,
            ExplicitGenerationSucceeded = explicitGenerationSucceeded
        };
    }

    /// <summary>스텝을 화면 번호(시퀀스 안 1-기반 위치, 두 자리)와 이름으로 보인다. 알람 띠 · 스텝 목록과 같은 번호다.</summary>
    internal static IReadOnlyList<string> StepLabelList(MachineProjectDocument project, string unitId, IEnumerable<string> stepIds)
    {
        var steps = project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unitId)?.Steps ?? [];
        return stepIds.Select(id => steps.FindIndex(step => step.Id == id) is var index and >= 0
                ? $"{index + 1:00} {steps[index].Name}".TrimEnd()
                : null)
            .OfType<string>().ToList();
    }

    // 알림 본문용: 앞 5개까지 "번호 이름", 나머지는 "외 n".
    private static string StepLabels(MachineProjectDocument project, string unitId, IEnumerable<string> stepIds)
    {
        var labels = StepLabelList(project, unitId, stepIds);
        const int shownLimit = 5;
        var text = string.Join(", ", labels.Take(shownLimit));
        return labels.Count > shownLimit ? text + " " + Format("R5A0.More", labels.Count - shownLimit) : text;
    }

    /// <summary>
    /// 다시 만들기를 막는 사용자 스텝 연결 알림(Seq.GenManualTransitionConflict). 스텝 ID · 연결 대상 ID를 쓰지 않는다(사용자 지시 2026-12-03).
    /// 사용자 스텝은 "#NN 이름"(ScreenNames.Step, 지금 시퀀스 기준), 연결 종류는 시퀀스 편집기와 같은 "다음" · "실패".
    /// 연결 대상은 지금 시퀀스에 있으면 "#NN 이름"(다시 만들면 없어지는 스텝), 없으면 직전 생성 기준선의 스텝 이름(마지막으로 알던 이름),
    /// 그것도 없으면 "레시피에 없는 스텝"이다. 알림은 글 한 줄이라 도움말 칸이 없어 원래 ID를 싣지 않는다.
    /// </summary>
    internal static string ManualTransitionConflictText(MachineProjectDocument project, MachineUnitDefinition unit, UnitSequenceManualTransitionConflict issue)
    {
        var sequence = project.Sequences.FirstOrDefault(item => item.UnitId == unit.Id);
        var unknown = OpenVisionLanguageService.T("ScreenName.UnknownStep");
        string step = sequence is null ? unknown : ScreenNames.Step(sequence, issue.StepId);
        string target = sequence is not null && sequence.Steps.Any(item => item is not null && item.Id == issue.TargetId) ? ScreenNames.Step(sequence, issue.TargetId)
            : unit.SequenceGeneration?.Baseline.FirstOrDefault(item => item is not null && item.Id == issue.TargetId)?.Name is { } lastName && !string.IsNullOrWhiteSpace(lastName) ? lastName
            : unknown;
        string transition = OpenVisionLanguageService.T("Sequence." + issue.Transition);
        return Format("Seq.GenManualTransitionConflict", unit.Name, step, transition, target);
    }

    /// <summary>R5ZM0: 노트 키가 지시하는 일의 고칠 단추. NoBranch는 "카메라가 없어"라고 하지만 카메라가 있어도 NG · OK 배출 위치가 없으면 나오므로, 그 유닛에 카메라가 없을 때만 단다. 해당 없으면 null.</summary>
    internal static UnitGuidanceFix? GuidanceOf(MachineProjectDocument project, MachineUnitDefinition unit, string noteKey, string noteText, IReadOnlyList<string>? arguments = null) => noteKey switch
    {
        "R5ZB0.NoBranch" when !project.Layouts.SelectMany(layout => layout.Components).Any(part => part.UnitId == unit.Id && part.Kind == LayoutComponentKind.Camera) => new(UnitGuidanceFixKind.Camera, unit.Id, noteText),
        "R5ZB0.NoSource" => new(UnitGuidanceFixKind.FeedOutside, unit.Id, noteText),
        // R5Z61: 알림 인수 [1] = 시야 밖 카메라 ID. 그 카메라를 고칠 수 있을 때만(장착 카메라 · 제품이 시야에 못 들어가는 시야 크기는 제외) 단다. 여러 대여도 첫 카메라 하나다(나머지는 본문 그대로).
        "R5Z61.OutOfView" when arguments is { Count: > 1 } && CameraViewFix(project, unit.Id, arguments[1]) is { } plan => new(UnitGuidanceFixKind.CameraView, unit.Id, noteText, plan),
        _ => null
    };

    // R5Z61 시야 고치기 계산(생성기 FixedProductSpot · FieldContains와 같은 식). 제품 길이 40은 생성기 CarrierLength(private)와 같다.
    // 새 X = 제품 자리 X(시야 가운데 X는 카메라 X). 시야 가운데 Y(Geometry.CenterY)와 제품 자리 Y의 차이가 시야 세로 반 이하면 Y는 그대로(null).
    // 카메라가 축에 장착됐거나 제품이 시야에 못 들어가는 시야 가로 · 해상도(CaptureFitCalculator.CameraX가 null)면 null.
    internal static CameraViewFixPlan? CameraViewFix(MachineProjectDocument project, string unitId, string cameraId)
    {
        var unit = project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == unitId);
        var parts = project.Layouts.SelectMany(layout => layout.Components).Where(part => part.UnitId == unitId).ToList();
        var camera = parts.FirstOrDefault(part => part.Id == cameraId && part.Kind == LayoutComponentKind.Camera);
        if (unit is null || camera is null || camera.MountedOnComponentId is not null) return null;
        if (project.Devices.FirstOrDefault(device => device.Id == camera.BehaviorBindingId)?.Camera?.Geometry is not { } geometry) return null;
        var frame = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.MachineFrame);
        double spotX = unit.FixedProductX ?? frame?.Transform.X ?? unit.BaseOrigin?.X ?? 0, spotY = unit.FixedProductY ?? frame?.Transform.Y ?? unit.BaseOrigin?.Y ?? 0;
        if (CaptureFitCalculator.CameraX(spotX, 40, geometry.FieldOfViewWidth, geometry.ResolutionWidth) is not { } fit) return null;
        double? newCenterY = Math.Abs(spotY - geometry.CenterY) > geometry.FieldOfViewHeight / 2 ? Math.Round(spotY, 1) : null;
        return new CameraViewFixPlan(camera.Id, string.IsNullOrEmpty(camera.Name) ? camera.Id : camera.Name, camera.Transform.X, fit.Value, newCenterY);
    }

    /// <summary>R5ZM0: 알림 단추는 하나뿐이다. 같은 일이든 다른 일이든 기존 단추(FixAddKind · 격자 옮기기)가 있으면 새 단추는 붙이지 않는다.</summary>
    internal static UnitGuidanceFix? ResolveGuidance(UnitGuidanceFix? guidance, LayoutComponentKind? fixAddKind, string? clippedUnitId) =>
        fixAddKind is null && clippedUnitId is null ? guidance : null;

    /// <summary>spec5:1116 R5Z10: 격자 중심(유닛의 고정 제품 X · Y)을 잘림이 없어지는 가장 가까운 값으로 옮길 앞 · 뒤 값. 옮길 수 없으면 null(프로젝트는 바꾸지 않는다).</summary>
    internal static UnitSequenceGridMove? FitClippedGrid(MachineProjectDocument project, string unitId) =>
        UnitSequenceGenerator.FitClippedGrid(project, unitId, StepName);

    /// <summary>R5Z10: 고정 제품 X · Y를 쓴다(시퀀스 다시 만들기는 호출자의 확정 몫). 알림 문구 "〈값〉 〈앞〉 → 〈뒤〉 mm"(바뀐 값마다 · 로 잇는다)를 돌려준다.</summary>
    internal static string WriteGridMove(MachineProjectDocument project, string unitId, UnitSequenceGridMove move)
    {
        var unit = project.Stations.SelectMany(station => station.Units).First(item => item.Id == unitId);
        (unit.FixedProductX, unit.FixedProductY) = (move.NewX, move.NewY);
        var changes = new List<string>();
        if (move.NewX != move.OldX) changes.Add(Format("R5Z10.Change", Format("R5Z10.FixedX"), Mm(move.OldX), Mm(move.NewX)));
        if (move.NewY != move.OldY) changes.Add(Format("R5Z10.Change", Format("R5Z10.FixedY"), Mm(move.OldY), Mm(move.NewY)));
        return Format("R5Z10.Moved", unit.Name, string.Join(" · ", changes));
    }

    /// <summary>
    /// spec5:1105 R5Q1b [유닛 설정] [적용]: 유닛 이름과 고정 제품 X · Y(null이면 그대로)를 쓴 뒤 WriteFixedJig를 부른다.
    /// 카메라 줄 계산이 FixedProductX · Y를 읽으므로 반드시 그 값을 먼저 쓴다. 돌려주는 알림은 WriteFixedJig와 같다.
    /// </summary>
    internal static string? WriteUnitSettings(MachineProjectDocument project, string unitId, string name, bool enabled, double? x, double? y, string? axisId)
    {
        var unit = project.Stations.SelectMany(station => station.Units).First(item => item.Id == unitId);
        unit.Name = name;
        if (x is { } fixedX) unit.FixedProductX = fixedX;
        if (y is { } fixedY) unit.FixedProductY = fixedY;
        return WriteFixedJig(project, unitId, enabled, axisId);
    }

    /// <summary>
    /// spec5:1105 R5Q1b: 유닛의 고정 지그 켜짐 · 얹을 곳(null = 고정 바닥)을 쓴다. 지그가 축에 얹히면 고정 카메라를 지그 제품 줄로 옮긴다(자동 생성 상태와 무관, 시퀀스 다시 만들기는 호출자의 확정 몫).
    /// 카메라 계산은 유닛 필드를 쓴 뒤에 한다(축 · 지그 값에 의존). 옮긴 카메라가 있으면 "부품: 앞 → 뒤 mm" 알림(여러 대면 줄바꿈으로 잇는다)을, 없으면 null을 돌려준다.
    /// </summary>
    internal static string? WriteFixedJig(MachineProjectDocument project, string unitId, bool enabled, string? axisId)
    {
        var unit = project.Stations.SelectMany(station => station.Units).First(item => item.Id == unitId);
        // spec5:341: 고정 지그가 없던 유닛(null)을 체크하지 않고 적용하면 fixture(false)를 만들지 않는다.
        if (unit.FixedJigEnabled is not null || enabled || axisId is not null) (unit.FixedJigEnabled, unit.FixedJigAxisId) = (enabled, axisId);
        var lines = new List<string>();
        foreach (var move in UnitSequenceGenerator.FitJigCameraLine(project, unitId))
        {
            var part = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(item => item.Id == move.ComponentId);
            var camera = project.Devices.FirstOrDefault(device => device.Id == move.DeviceId)?.Camera;
            if (part is null || camera is null) continue;
            if (move.AxisIsX)
            {
                part.Transform.Y = move.NewPosition;
                if (camera.Geometry is not null) camera.Geometry = camera.Geometry with { CenterY = move.NewCenterY };
            }
            else part.Transform.X = move.NewPosition;

            // X 이송 축은 줄이 Y(시야 중심 Y 기준 앞 값), Y 이송 축은 줄이 X.
            lines.Add(Format("R5Q1b.CameraMoved", part.Name, Format("R5Z10.Change", Format(move.AxisIsX ? "R5Q1b.CameraY" : "R5Q1b.CameraX"),
                Mm(move.AxisIsX ? move.OldCenterY : move.OldPosition), Mm(move.NewPosition))));
        }

        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    // spec5:921 R5J1 · 1113 R5V11 · 1117 R5Z12: 쓰이지 않은 장치의 이유 문구 키. 같은 생성기 이유라도 유닛의 장치 구성에 따라 이유가 달라진다.
    private static string UnusedReasonKey(IReadOnlyList<LayoutComponentDefinition> unitParts, UnitSequenceUnusedComponent unused)
    {
        bool Has(params LayoutComponentKind[] kinds) => unitParts.Any(part => kinds.Contains(part.Kind));
        var kind = unitParts.FirstOrDefault(part => part.Id == unused.ComponentId)?.Kind;
        return unused.Reason switch
        {
            // 준비 점검 RobotNotUsed(robotNoCamera)와 같은 조건: 로봇 스텝은 카메라 판정 뒤 OK · NG 자리로 옮기는 흐름이라 카메라가 없으면 만들지 않는다.
            UnitSequenceUnusedReason.NotGenerated when kind == LayoutComponentKind.Robot && !Has(LayoutComponentKind.Camera) => "R5J1.Reason.RobotNoCamera",
            UnitSequenceUnusedReason.NoConveyor => "R5J1.Reason.NoConveyor",
            UnitSequenceUnusedReason.NoExitPosition => "R5J1.Reason.NoExitPosition",
            UnitSequenceUnusedReason.AxisWithoutCamera when !Has(LayoutComponentKind.Conveyor, LayoutComponentKind.RotaryStage, LayoutComponentKind.Camera) => "R5V11.Reason",
            UnitSequenceUnusedReason.CylinderNotPusher when Has(LayoutComponentKind.Camera) && !Has(LayoutComponentKind.Conveyor, LayoutComponentKind.RotaryStage, LayoutComponentKind.Robot) => "R5Z12.Reason",
            UnitSequenceUnusedReason.EarlierInspectionBranch => "RunCheck.UnusedWhy.EarlierInspectionBranch",
            // 역할 검증 3회차: 푸셔 · 센서가 "자동 생성 규칙이 쓰지 않음"으로만 나와 왜 빠졌는지 알 수 없었다. 생성기 이유를 그대로 문구로 보인다.
            UnitSequenceUnusedReason.CylinderNotPusher => "R5J1.Reason.CylinderNoRole",
            UnitSequenceUnusedReason.ProductNotSensed => "R5J1.Reason.SensorNotProduct",
            _ => "R5J1.Reason.Other"
        };
    }

    // spec5:1107 R5A0: 다시 만든 알림의 스텝 변화. 이름 다중집합(같은 이름은 개수까지)으로 앞 · 뒤를 비교한다.
    // 첫 줄에 붙일 조각을 돌려주고, 바뀐 스텝이 있으면 둘째 줄(빠진 스텝 · 새 스텝)을 lines로 낸다.
    internal static string StepChange(IReadOnlyList<string> before, IReadOnlyList<string> after, out string lines)
    {
        static List<string> Missing(IReadOnlyList<string> source, IReadOnlyList<string> other)
        {
            var counts = other.GroupBy(name => name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            var missing = new List<string>();
            foreach (var name in source)
            {
                if (counts.TryGetValue(name, out int left) && left > 0) counts[name] = left - 1;
                else missing.Add(name);
            }

            return missing;
        }

        string Names(string countKey, string namedKey, List<string> names) => names.Count == 0 ? Format(countKey, names.Count)
            : Format(namedKey, names.Count, string.Join(", ", names.Take(3)) + (names.Count > 3 ? " " + Format("R5A0.More", names.Count - 3) : string.Empty));

        var gone = Missing(before, after);
        var added = Missing(after, before);
        if (gone.Count == 0 && added.Count == 0)
        {
            lines = string.Empty;
            return " " + Format("R5A0.NoChange", after.Count);
        }

        lines = "\n" + Names("R5A0.Gone", "R5A0.GoneNamed", gone) + " · " + Names("R5A0.Added", "R5A0.AddedNamed", added);
        return " " + (before.Count != after.Count ? Format("R5A0.CountChanged", before.Count, after.Count) : Format("R5A0.Count", after.Count)) + " · " + Format("R5A0.Undo");
    }

    /// <summary>
    /// 읽기 전용 미리 계산: 프로젝트 복사본에 Apply를 돌려, 복사본에서 사라진 기존 스텝을 지울 스텝으로 센다(원본은 바꾸지 않는다).
    /// 복사본을 만들지 못하면 null — 호출자는 가짜 숫자를 쓰지 말고 멈춰야 한다.
    /// </summary>
    public static UnitSequenceGenerationPreview? Preview(MachineProjectDocument project, string? explicitUnitId, Func<string, bool>? skipUnit = null) =>
        PreviewCore(project, explicitUnitId, skipUnit, change: null);

    /// <summary>
    /// 역할 실습 R2(2026-12-06) 결함 1: 실행 전 점검 · 알람 띠의 값 고치기 단추(SetValue)는 확정 때 자동 생성이 켜진 유닛을 저절로 다시 만든다.
    /// 복사본에 같은 값 고치기(change)를 하고 저절로 다시 만들기(Apply, 누른 유닛 없음)를 돌려 지워질 기존 스텝을 센다. 원본은 바꾸지 않는다.
    /// 값 고치기를 복사본에 하지 못했으면 지울 스텝 없음으로 본다(원본 적용도 같은 이유로 실패한다). 복사본을 만들지 못하면 null.
    /// </summary>
    public static UnitSequenceGenerationPreview? PreviewAfterChange(MachineProjectDocument project, Func<MachineProjectDocument, bool> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        return PreviewCore(project, explicitUnitId: null, skipUnit: null, change);
    }

    internal static IEnumerable<string> CompareRoutes(SequenceDefinition before, SequenceDefinition after)
    {
        var old = before.Steps.ToLookup(step => step.Id, StringComparer.Ordinal);
        var updated = after.Steps.ToLookup(step => step.Id, StringComparer.Ordinal);
        foreach (var step in after.Steps)
        {
            if (old[step.Id].ToArray() is not [var previous] || updated[step.Id].Count() != 1) continue;
            foreach (var (kind, from, to) in new[]
            {
                ("Sequence.Next", previous.NextStepId, step.NextStepId),
                ("Seq.RouteFailure", previous.FailureStepId, step.FailureStepId),
                ("Sequence.Error", previous.ErrorStepId, step.ErrorStepId)
            })
            {
                if (from == to || string.IsNullOrEmpty(from) && string.IsNullOrEmpty(to)) continue;
                var source = ScreenNames.Step(before, previous.Id);
                var left = string.IsNullOrEmpty(from) ? "—" : ScreenNames.Step(before, from);
                var right = string.IsNullOrEmpty(to) ? "—" : ScreenNames.Step(after, to);
                yield return $"{source} · {OpenVisionLanguageService.T(kind)}   {left} → {right}";
            }
        }
    }

    private static UnitSequenceGenerationPreview? PreviewCore(MachineProjectDocument project, string? explicitUnitId, Func<string, bool>? skipUnit, Func<MachineProjectDocument, bool>? change)
    {
        ArgumentNullException.ThrowIfNull(project);
        MachineProjectDocument trial;
        try
        {
            var store = new ProjectDocumentStore();
            trial = store.Load(store.Serialize(project));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }

        var before = trial.Sequences.Where(sequence => !string.IsNullOrEmpty(sequence.UnitId))
            .GroupBy(sequence => sequence.UnitId!, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.SelectMany(sequence => sequence.Steps).Select(step => (step.Id, step.Name)).ToList(), StringComparer.Ordinal);
        var previousParts = trial.Layouts.SelectMany(layout => layout.Components).Select(part => part.Id).ToHashSet(StringComparer.Ordinal);
        if (change is not null && !change(trial)) return new UnitSequenceGenerationPreview(string.Empty, []);
        var outcome = Apply(trial, explicitUnitId, skipUnit);
        var removed = new List<string>();
        var duplicateNames = new List<string>();
        var changedNames = new List<string>();
        var routeChanges = new List<string>();
        var addedNames = new List<string>();
        int unchanged = 0;
        int duplicateCount = 0;
        foreach (var unitId in outcome.ChangedUnitIds)
        {
            // Compare with the original project, since Apply has already mutated the preview copy.
            var previous = project.Sequences.Where(sequence => sequence.UnitId == unitId)
                .SelectMany(sequence => sequence.Steps.Select((step, index) => (step, index))).ToLookup(item => item.step.Id, StringComparer.Ordinal);
            foreach (var sequence in trial.Sequences.Where(sequence => sequence.UnitId == unitId))
            {
                if (project.Sequences.FirstOrDefault(item => item.Id == sequence.Id && item.UnitId == unitId) is { } original)
                    routeChanges.AddRange(CompareRoutes(original, sequence));

                for (int i = 0; i < sequence.Steps.Count; i++)
                {
                    var step = sequence.Steps[i];
                    var matches = previous[step.Id];
                    if (!matches.Any())
                    {
                        addedNames.Add(ScreenNames.Step(sequence, step.Id));
                        continue;
                    }
                    if (matches.Count() == 1 && matches.First().index == i &&
                        JsonSerializer.Serialize(matches.First().step) == JsonSerializer.Serialize(step))
                        unchanged++;
                    else
                        changedNames.Add(ScreenNames.Step(sequence, step.Id));
                }
            }
            if (!before.TryGetValue(unitId, out var oldSteps)) continue;
            var keptIds = trial.Sequences.Where(sequence => sequence.UnitId == unitId).SelectMany(sequence => sequence.Steps).Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
            var duplicates = outcome.DuplicateStepIds?.GetValueOrDefault(unitId);
            duplicateCount += duplicates?.Count ?? 0;
            removed.AddRange(oldSteps.Where(step => !keptIds.Contains(step.Id) && duplicates?.Contains(step.Id) != true).Select(step => step.Name));
            // 빼는 중복 스텝도 사용자 스텝이라 확인 창에 번호와 이름을 보인다(I 3장 2번 · G 3장 1번: 무엇이 빠지는지 몰랐다).
            if (duplicates is { Count: > 0 })
                duplicateNames.AddRange(oldSteps.Select((step, index) => (step, index)).Where(item => duplicates.Contains(item.step.Id))
                    .Select(item => $"{item.index + 1:00} {item.step.Name}".TrimEnd()));
        }

        var units = project.Stations.SelectMany(station => station.Units).ToList();
        IReadOnlyList<string> names = outcome.ChangedUnitIds.Count > 0 ? outcome.ChangedUnitIds : explicitUnitId is null ? Array.Empty<string>() : new[] { explicitUnitId };
        var unitNames = string.Join(", ", names.Select(id => units.FirstOrDefault(unit => unit.Id == id)?.Name ?? id));
        return new UnitSequenceGenerationPreview(unitNames, removed)
        {
            AddedStepNames = addedNames,
            UnchangedCount = unchanged,
            ChangedStepNames = changedNames,
            RouteChanges = routeChanges,
            DuplicateStepCount = duplicateCount,
            RetainedRobotSteps = outcome.Merges?.Values.Sum(merge => merge.RetainedRobotSteps) ?? 0,
            ValueReview = explicitUnitId is not null && change is null && outcome.ExplicitGenerationSucceeded
                && !TableNgSlots.NeedsFirstPick(project, explicitUnitId) ? SequenceValueReview.Create(project, trial, explicitUnitId) : null,
            TableWithoutNgBranch = trial.Sequences.Any(sequence => sequence.UnitId is { } unitId
                && names.Contains(unitId) && TableWithoutNgBranch(trial, unitId, sequence.Steps)),
            RejectionNotice = explicitUnitId is null ? null : outcome.RejectedUnits?.GetValueOrDefault(explicitUnitId),
            AddedNgBox = trial.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == explicitUnitId)
                ?.SequenceGeneration?.CreatedComponents.Any(part => part.Key.StartsWith("ng-exit:", StringComparison.Ordinal)
                    && !previousParts.Contains(part.ComponentId)) == true,
            RelinkedManualStepNames = outcome.ChangedUnitIds.SelectMany(id => outcome.RelinkedManualSteps.GetValueOrDefault(id) ?? []).ToList(),
            DuplicateStepNames = duplicateNames
        };
    }

    internal static bool TableWithoutNgBranch(MachineProjectDocument project, string unitId, IReadOnlyList<SequenceStepDefinition> steps)
    {
        var layout = project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
        var parts = layout?.Components.Where(part => part.UnitId == unitId).ToList() ?? [];
        return !parts.Any(part => part.Kind == LayoutComponentKind.Conveyor || part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute == "NG")
            && parts.Any(part => part.Kind == LayoutComponentKind.RotaryStage && project.Devices.Any(device => device.IndexTable?.RotaryStageComponentId == part.Id))
            && parts.Any(part => part.Kind == LayoutComponentKind.Camera)
            && steps.All(step => step.Action != SequenceStepAction.BranchInspection);
    }

    internal static string StepName(string role, string target) => Format(role.StartsWith("R6A5.", StringComparison.Ordinal) ? role : "SequenceGeneration.Step." + role, target);

    /// <summary>R5ZH1 · R5ZL0: 유닛의 첫 스텝 기본 이름. 앞 유닛이 없으면 "투입", 있으면 "받기" + "(앞 유닛에서)". 생성기(UnitSequenceGenerator.FirstStep)와 같은 조립이어야 한다.</summary>
    internal static string FeedStepName(MachineUnitDefinition unit, MachineUnitDefinition? upstream, string? receiverName = null) =>
        upstream is null
            ? StepName("feed", receiverName ?? unit.Name)
            : StepName("receive", receiverName ?? unit.Name) + StepName("receive-from", string.IsNullOrEmpty(upstream.Name) ? upstream.Id : upstream.Name);

    internal static IEnumerable<MachineUnitDefinition> ReceiveFromCandidates(MachineProjectDocument project, string receiverId)
    {
        var units = project.Stations.SelectMany(station => station.Units)
            .GroupBy(unit => unit.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        foreach (var candidate in units.Values)
        {
            var visited = new HashSet<string>(StringComparer.Ordinal) { receiverId };
            string? cursor = candidate.Id;
            while (!string.IsNullOrEmpty(cursor) && units.TryGetValue(cursor, out var upstream) && visited.Add(cursor))
                cursor = upstream.ReceiveFromUnitId;
            if (cursor is null || !visited.Contains(cursor)) yield return candidate;
        }
    }

    internal static bool CanSetReceiveFrom(MachineProjectDocument project, string receiverId, string? sourceId) =>
        string.IsNullOrEmpty(sourceId) || ReceiveFromCandidates(project, receiverId).Any(unit => unit.Id == sourceId);

    internal static bool WriteReceiveFrom(MachineProjectDocument project, MachineUnitDefinition unit, string? sourceId, IEnumerable<SequenceDefinition> sequences, string? receiverName = null)
    {
        var units = project.Stations.SelectMany(station => station.Units);
        MachineUnitDefinition? Find(string? id) => string.IsNullOrEmpty(id) ? null : units.FirstOrDefault(other => other.Id == id && other.Id != unit.Id);
        var oldName = FeedStepName(unit, Find(unit.ReceiveFromUnitId));
        var newName = FeedStepName(unit, Find(sourceId), receiverName);
        bool renamed = false;
        foreach (var sequence in sequences)
        {
            var first = sequence.Steps.FirstOrDefault(step => step.Action is SequenceStepAction.FeedUnitWorkpiece or SequenceStepAction.ReceiveUnitWorkpiece);
            if (first is null || first.Name != oldName || first.Name == newName) continue;
            first.Name = newName;
            if (unit.SequenceGeneration?.Baseline.FirstOrDefault(saved => saved.Id == first.Id) is { } baseline && baseline.Name == oldName)
                baseline.Name = newName;
            renamed = true;
        }
        unit.ReceiveFromUnitId = string.IsNullOrEmpty(sourceId) ? null : sourceId;
        return renamed;
    }

    private static IEnumerable<string> RobotReasonLines(MachineProjectDocument project, UnitSequenceRegenerationResult result) =>
        result.Generation.UnusedComponents
            .Where(item => item.Reason is UnitSequenceUnusedReason.RobotNeedsTwoConveyors or UnitSequenceUnusedReason.RobotPointOffConveyor or UnitSequenceUnusedReason.RobotNeedsConveyorSensors)
            .Select(unused => Format("RunCheck.Generator.Unused." + unused.Reason, StageName(project, unused.ComponentId)));

    private static string Format(string key, params object[] arguments) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), arguments);

    // 라인 F 점검 경고(Sequence.CaptureOutsideFovExpected)와 같은 mm 표기: 소수 첫째 자리까지, 문화권과 무관한 점.
    private static string Mm(double value) => Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture);

    // 부품 이름. 이름이 없거나 배치에 없는 부품도 부품 ID 대신 "이름 없는 장치"로 보인다(사용자 지시 2026-12-03).
    private static string StageName(MachineProjectDocument project, string componentId) =>
        project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(part => part.Id == componentId)?.Name is { } name && !string.IsNullOrWhiteSpace(name)
            ? name : OpenVisionLanguageService.T("ScreenName.UnnamedDevice");

    // "OK 배출구 · EX-01": 장비 목록과 같은 화면 태그(활성 배치 기준)가 있으면 붙이고, 없으면 이름만.
    private static string StageLabel(MachineProjectDocument project, IReadOnlyDictionary<string, string> tags, string componentId) =>
        tags.TryGetValue(componentId, out var tag) ? StageName(project, componentId) + " · " + tag : StageName(project, componentId);

    // D6: 재료 흐름 켜기, 위치의 컨베이어 연결, 비어 있는 배출 route 채우기.
    private static void FitMaterialData(MachineProjectDocument project, MachineUnitDefinition unit, List<string> notices)
    {
        if (!project.MaterialFlow.Enabled)
        {
            project.MaterialFlow.Enabled = true;
            notices.Add(Format("SequenceGeneration.MaterialFlowEnabled"));
        }

        var layout = project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
        var parts = layout?.Components.Where(part => part.UnitId == unit.Id).ToList() ?? [];
        var conveyors = parts.Where(part => part.Kind == LayoutComponentKind.Conveyor).ToList();
        // 컨베이어가 없고 IndexTable 장치가 묶인 회전 스테이지가 있으면 투입 · 배출 위치를 그 테이블 부품에 잇는다(시안 R220).
        if (conveyors.Count == 0)
            conveyors = parts.Where(part => part.Kind == LayoutComponentKind.RotaryStage && project.Devices.Any(device => device.Kind == DeviceKind.IndexTable && device.IndexTable?.RotaryStageComponentId == part.Id)).ToList();
        foreach (var position in parts.Where(part => part.Kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition && string.IsNullOrEmpty(part.MaterialConveyorId)))
        {
            var conveyor = conveyors.FirstOrDefault(item => Overlaps(item, position)) ?? (conveyors.Count == 1 ? conveyors[0] : null);
            if (conveyor is null)
            {
                notices.Add(Format("SequenceGeneration.ConveyorUnresolved", position.Name));
                continue;
            }

            position.MaterialConveyorId = conveyor.Id;
            notices.Add(Format("SequenceGeneration.Connected", position.Name, conveyor.Name));
        }

        var routeless = parts.Where(part => part.Kind == LayoutComponentKind.ExitPosition && string.IsNullOrEmpty(part.MaterialRoute)).ToList();
        foreach (var exit in routeless)
        {
            if (routeless.Count > 1)
            {
                notices.Add(Format("SequenceGeneration.RouteUnresolved", exit.Name));
                continue;
            }

            exit.MaterialRoute = "auto";
            notices.Add(Format("SequenceGeneration.RouteFilled", exit.Name, OpenVisionLanguageService.T("MaterialFlow.AutoRoute")));
        }
    }

    // shortcut: 컨베이어 회전 0 가정(축 정렬 사각형) — 회전된 컨베이어 라인이 생기면 로컬 좌표로 판정
    private static bool Overlaps(LayoutComponentDefinition conveyor, LayoutComponentDefinition position) =>
        Math.Abs(position.Transform.X - conveyor.Transform.X) <= conveyor.Size.Width / 2 + ConveyorMatchMargin
        && Math.Abs(position.Transform.Y - conveyor.Transform.Y) <= conveyor.Size.Height / 2 + ConveyorMatchMargin;

    // 제안된 NG 배출 박스를 배치에 넣고, 만든 부품을 생성 상태에 기록한 뒤 다시 생성한다. 넣지 못하면 알림만 남기고 그 제안은 건너뛴다.
    private static UnitSequenceRegenerationResult AddProposedComponents(MachineProjectDocument project, MachineUnitDefinition unit, UnitSequenceGenerationDefinition? previousState, UnitSequenceRegenerationResult result, List<string> notices, bool keepManualSteps = false)
    {
        // 다시 생성할 때 병합 기준선은 이전 값이어야 한다(새 기준선을 넣으면 아직 없는 현재 스텝을 사용자가 모두 지운 것으로 읽는다).
        var state = new UnitSequenceGenerationDefinition { Enabled = true, Baseline = previousState?.Baseline ?? [], CreatedComponents = result.State.CreatedComponents, InspectBeforeRobotPick = result.State.InspectBeforeRobotPick };
        foreach (var proposal in result.Generation.ProposedComponents)
        {
            var added = new LayoutComponentAuthoringService().TryAdd(project, LayoutComponentKind.ExitPosition, worldX: proposal.Component.Transform.X, worldY: proposal.Component.Transform.Y, unitId: unit.Id);
            if (!added.IsSuccess)
            {
                notices.Add(Format("SequenceGeneration.NgExitFailed", unit.Name));
                continue;
            }

            var exit = added.Component!;
            exit.MaterialConveyorId = proposal.Component.MaterialConveyorId;
            exit.MaterialRoute = proposal.Component.MaterialRoute;
            exit.Name = OpenVisionLanguageService.T("SequenceGeneration.NgExitName");
            state.CreatedComponents.Add(new UnitSequenceCreatedComponentDefinition { Key = proposal.Key, ComponentId = exit.Id });
            notices.Add(Format("SequenceGeneration.NgExitAdded", exit.Name));
        }

        unit.SequenceGeneration = state;
        return UnitSequenceGenerator.Regenerate(project, unit.Id, StepName, keepManualSteps);
    }

    // R5C1: P3가 없으면 P3와 NG 놓기 자리를 컨베이어 A 건너편(로봇 반대쪽) 가장자리에서 200 mm 밖에 만든다. 이미 있는 P3 · 가까운 NG 출구(R485 짝, FindNgPairExit)는 그대로 둔다.
    // R6A6: NG가 아닌 출구가 유닛에 하나도 없으면 B 끝 − 50 mm · B 가운데 Y에 "OK 배출구"를 만든다.
    // 앱의 컨베이어 X는 중심 기준이라 시안 x = round(B.x + B.length − 50)(시작 기준)은 X + 길이/2 − 50과 같은 실제 위치다.
    // shortcut: 컨베이어 X는 생성기와 같이 중심 기준(끝 = X + 길이/2)으로 본다. 생성기가 B 범위 밖 출구를 쓰지 않아서다. OK 배출구는 지워도 다음 생성에서 다시 만든다(지운 부품 기억 없음).
    private static bool AddRobotLineParts(MachineProjectDocument project, MachineUnitDefinition unit, IReadOnlyList<SequenceStepDefinition> steps, List<string> notices)
    {
        var layout = project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
        var parts = layout?.Components.Where(part => part.UnitId == unit.Id).ToList() ?? [];
        var conveyors = parts.Where(part => part.Kind == LayoutComponentKind.Conveyor && part.Transform.RotationDegrees == 0).ToList();
        static bool Inside(LayoutComponentDefinition conveyor, RobotPointDefinition point) =>
            Math.Abs(point.X - conveyor.Transform.X) <= conveyor.Size.Width / 2 && Math.Abs(point.Y - conveyor.Transform.Y) <= conveyor.Size.Height / 2;
        bool added = false;
        foreach (var robotPart in parts.Where(part => part.Kind == LayoutComponentKind.Robot && steps.Any(step => step.Id == $"auto.{part.Id}.p2.on")))
        {
            var device = project.Devices.FirstOrDefault(item => item.Id == robotPart.BehaviorBindingId);
            if (device?.Robot is not { Points.Count: >= 2 } robot) continue;
            var a = conveyors.FirstOrDefault(conveyor => Inside(conveyor, robot.Points[0]));
            var b = conveyors.FirstOrDefault(conveyor => conveyor != a && Inside(conveyor, robot.Points[1]));
            if (a is null || b is null) continue;

            var authoring = new LayoutComponentAuthoringService();
            if (robot.Points.All(point => point.Id != "p3"))
            {
                double x = robot.Points[0].X, y = LayoutComponentAuthoringFactory.NgPlaceFarEdgeY(robotPart, a);
                LayoutComponentAuthoringFactory.AddRobotNgPoint(project, device, robotPart.Id, robotPart.Name, robot, x, y, OpenVisionLanguageService.T("Robot.Point.NgPlace"));
                notices.Add(Format("R5C1.NgPlaceAdded2"));
                added = true;
                if (OpenVisionLab.Machine.Simulation.Readiness.RunCheckItemBuilder.FindNgPairExit(layout!.Components, x, y) is null
                    && authoring.TryAdd(project, LayoutComponentKind.ExitPosition, worldX: x, worldY: y, unitId: unit.Id) is { IsSuccess: true, Component: { } ngExit })
                {
                    (ngExit.MaterialConveyorId, ngExit.MaterialRoute, ngExit.Name) = (a.Id, "NG", OpenVisionLanguageService.T("SequenceGeneration.NgExitName"));
                    notices.Add(Format("R5C1.NgExitAdded2", StageLabel(project, DeviceDisplayTag.ForLayout(project, layout), ngExit.Id)));
                }
            }

            if (!layout!.Components.Any(part => part.UnitId == unit.Id && part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute != "NG")
                && authoring.TryAdd(project, LayoutComponentKind.ExitPosition, worldX: b.Transform.X + b.Size.Width / 2 - 50, worldY: b.Transform.Y, unitId: unit.Id) is { IsSuccess: true, Component: { } okExit })
            {
                (okExit.MaterialConveyorId, okExit.MaterialRoute, okExit.Name) = (b.Id, "OK", OpenVisionLanguageService.T("R6A6.OkExitName"));
                okExit.Size.Width = 80; // 시안 OK 배출구 zone 80
                // 배출구 · 컨베이어 ID 대신 "이름 · 화면 태그"(OK 배출구 · EX-02, 컨베이어 B · CV-02, 사용자 지시 2026-12-03).
                var exitTags = DeviceDisplayTag.ForLayout(project, layout);
                notices.Add(Format("R6A6.OkExitAdded2", StageLabel(project, exitTags, okExit.Id), StageLabel(project, exitTags, b.Id), StageName(project, b.Id)));
                added = true;
            }
        }

        // R5Y1: 컨베이어 1개 + 로봇 + 검사 카메라 1대 유닛에 P3 · NG 놓기 자리 · OK 놓기 자리가 없으면 채운다(근처 것 사용 → 사용자가 넣은 NG 배출 위치에서 P3를 만듦 → 없으면 새로 만듦).
        // 이미 있는 P3 · 배출 위치는 그대로 둔다(P3가 NG 배출 위치 근처가 아니면 생성기가 P3를 사용자 NG 배출 위치로 맞춘다).
        // shortcut: 놓기 자리는 지워도 다음 생성에서 다시 만든다(지운 부품 기억 없음), 필요해지면 CreatedComponents에 기록한다.
        if (conveyors.Count == 1 && UnitSequenceGenerator.IsRobotInspectUnit(project, unit.Id)
            && parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Robot && project.Devices.FirstOrDefault(item => item.Id == part.BehaviorBindingId)?.Robot is not null) is { } inspectRobot
            && project.Devices.First(item => item.Id == inspectRobot.BehaviorBindingId) is { Robot: { } inspectDefinition } inspectDevice
            && parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.Camera) is { } inspectCamera)
        {
            var line = conveyors[0];
            var inspectAuthoring = new LayoutComponentAuthoringService();
            if (inspectDefinition.Points.Count < 3)
            {
                var userNg = parts.FirstOrDefault(part => part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute == "NG");
                double x = Math.Round(userNg?.Transform.X ?? inspectCamera.Transform.X, 1), y = Math.Round(userNg?.Transform.Y ?? LayoutComponentAuthoringFactory.NgPlaceFarEdgeY(inspectRobot, line), 1);
                LayoutComponentAuthoringFactory.AddRobotNgPoint(project, inspectDevice, inspectRobot.Id, inspectRobot.Name, inspectDefinition, x, y, OpenVisionLanguageService.T("Robot.Point.NgPlace"));
                notices.Add(Format("R5C1.NgPlaceAdded2"));
                added = true;
            }

            var p3 = inspectDefinition.Points[2];
            if (!layout!.Components.Any(part => part.UnitId == unit.Id && part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute == "NG")
                && inspectAuthoring.TryAdd(project, LayoutComponentKind.ExitPosition, worldX: p3.X, worldY: p3.Y, unitId: unit.Id) is { IsSuccess: true, Component: { } ngSpot })
            {
                (ngSpot.MaterialConveyorId, ngSpot.MaterialRoute, ngSpot.Name) = (line.Id, "NG", OpenVisionLanguageService.T("R5Y1.NgPlaceName"));
                notices.Add(Format("R5C1.NgExitAdded2", StageLabel(project, DeviceDisplayTag.ForLayout(project, layout), ngSpot.Id)));
                added = true;
            }

            var p2 = inspectDefinition.Points[1];
            if (!layout!.Components.Any(part => part.UnitId == unit.Id && part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute != "NG")
                && inspectAuthoring.TryAdd(project, LayoutComponentKind.ExitPosition, worldX: p2.X, worldY: p2.Y, unitId: unit.Id) is { IsSuccess: true, Component: { } okSpot })
            {
                (okSpot.MaterialConveyorId, okSpot.MaterialRoute, okSpot.Name) = (line.Id, "OK", OpenVisionLanguageService.T("R5Y1.OkPlaceName"));
                notices.Add(Format("R5Y1.OkPlaceAdded2", StageLabel(project, DeviceDisplayTag.ForLayout(project, layout), okSpot.Id)));
                added = true;
            }
        }

        return added;
    }

    private static void PrepareFixedJigRobot(MachineProjectDocument project, MachineUnitDefinition unit, List<string> notices,
        List<UnitSequenceCreatedComponentDefinition> createdMarkers)
    {
        if (UnitSequenceGenerator.FindFixedJigRobotSetup(project, unit.Id) is not { } setup) return;
        var layout = project.Layouts.First(item => item.Components.Contains(setup.Robot));
        var device = project.Devices.Single(item => item.Id == setup.Robot.BehaviorBindingId);
        var robot = device.Robot!;
        var authoring = new LayoutComponentAuthoringService();
        IEnumerable<LayoutComponentDefinition> Exits(string route) => layout.Components.Where(part =>
            part.UnitId == unit.Id && part.Kind == LayoutComponentKind.ExitPosition && part.MaterialRoute == route);
        bool Covers(LayoutComponentDefinition exit, RobotPointDefinition point) =>
            Math.Abs(exit.Transform.X - point.X) <= exit.Size.Width / 2 && Math.Abs(exit.Transform.Y - point.Y) <= exit.Size.Height / 2;
        var authoredNg = Exits("NG").FirstOrDefault(exit => exit.Name != Format("SequenceGeneration.FixedJigRobotNgPlace"));
        if (robot.Points.Count == 2)
        {
            var p2 = robot.Points[1];
            LayoutComponentAuthoringFactory.AddRobotNgPoint(project, device, setup.Robot.Id, setup.Robot.Name, robot,
                authoredNg?.Transform.X ?? p2.X,
                authoredNg?.Transform.Y ?? p2.Y + (p2.Y < setup.ProductY ? -120 : 120), OpenVisionLanguageService.T("Robot.Point.NgPlace"));
            notices.Add(Format("SequenceGeneration.FixedJigRobotPointAdded", robot.Points[2].Name));
        }
        if (robot.Points.Count == 3)
        {
            LayoutComponentAuthoringFactory.AddRobotGeneratedPoint(project, device, setup.Robot.Id, setup.Robot.Name, robot,
                "p4", Format("SequenceGeneration.FixedJigRobotCapturePoint"), setup.CameraX, setup.CameraY);
            notices.Add(Format("SequenceGeneration.FixedJigRobotPointAdded", robot.Points[3].Name));
        }
        if (robot.Points.Count < 4) return;
        var p3 = robot.Points[2];
        if (authoredNg is not null && !Covers(authoredNg, p3) && !Exits("NG").Any(exit => Covers(exit, p3)))
        {
            (p3.X, p3.Y) = (authoredNg.Transform.X, authoredNg.Transform.Y);
            notices.Add(Format("SequenceGeneration.FixedJigRobotPointAligned", p3.Name, authoredNg.Name));
        }
        var p4 = robot.Points[3];
        var camera = project.Devices.Single(item => item.Id == setup.Camera.BehaviorBindingId).Camera!;
        if (camera.Geometry is { } geometry &&
            (Math.Abs(p4.X - setup.CameraX) > geometry.FieldOfViewWidth / 2 || Math.Abs(p4.Y - setup.CameraY) > geometry.FieldOfViewHeight / 2))
        {
            (p4.X, p4.Y) = (setup.CameraX, setup.CameraY);
            notices.Add(Format("SequenceGeneration.FixedJigRobotPointAligned", p4.Name, setup.Camera.Name));
        }
        foreach (var (route, point, nameKey) in new[]
        {
            ("OK", robot.Points[1], "SequenceGeneration.FixedJigRobotOkPlace"),
            ("NG", p3, "SequenceGeneration.FixedJigRobotNgPlace")
        })
        {
            if (Exits(route).Any(exit => Covers(exit, point))) continue;
            if (authoring.TryAdd(project, LayoutComponentKind.ExitPosition, worldX: point.X, worldY: point.Y, unitId: unit.Id)
                is not { IsSuccess: true, Component: { } exit }) continue;
            (exit.Transform.X, exit.Transform.Y) = (point.X, point.Y);
            (exit.MaterialRoute, exit.Name) = (route, Format(nameKey));
            createdMarkers.Add(new() { Key = PlaceMarkerKey(exit), ComponentId = exit.Id });
            notices.Add(Format("SequenceGeneration.FixedJigRobotExitAdded", exit.Name));
        }
    }

    // The persisted generator-owned record also captures the original marker, including its route and link.
    private const string PlaceMarkerKeyPrefix = "fixed-jig-place:v1:";

    private static string PlaceMarkerKey(LayoutComponentDefinition marker) =>
        PlaceMarkerKeyPrefix + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(marker)));

    private static IReadOnlyList<LayoutComponentDefinition> FindUneditedPlaceMarkers(MachineProjectDocument project, MachineUnitDefinition unit)
    {
        if (unit.SequenceGeneration is not { } state || ActiveLayout(project) is not { } layout) return [];
        return state.CreatedComponents.Where(item => item.Key.StartsWith(PlaceMarkerKeyPrefix, StringComparison.Ordinal))
            .Select(item => layout.Components.FirstOrDefault(marker => marker.Id == item.ComponentId && marker.UnitId == unit.Id
                && marker.Kind == LayoutComponentKind.ExitPosition && item.Key == PlaceMarkerKey(marker)))
            .OfType<LayoutComponentDefinition>().ToArray();
    }

    private static IReadOnlyList<LayoutComponentDefinition> RemoveUnusedTablePlaceMarkers(MachineProjectDocument project,
        MachineUnitDefinition unit, SequenceDefinition? existing, UnitSequenceRegenerationResult result, IReadOnlyList<LayoutComponentDefinition> candidates)
    {
        if (candidates.Count == 0 || ActiveLayout(project) is not { } layout) return [];
        var peers = layout.Components.Where(part => part.UnitId == unit.Id).ToArray();
        if (peers.Any(part => part.Kind == LayoutComponentKind.Conveyor)
            || project.Devices.Where(device => device.IndexTable is { } indexTable
                && peers.Any(part => part.Kind == LayoutComponentKind.RotaryStage && part.Id == indexTable.RotaryStageComponentId)).ToArray()
                is not [{ IndexTable: { } table }]
            || !result.Steps.Any(step => step.Action == SequenceStepAction.SetSignal && step.TargetId == table.IndexCommandChannelId))
            return [];

        var authoring = new LayoutComponentAuthoringService();
        var removed = new List<LayoutComponentDefinition>();
        var unusedIds = result.Generation.UnusedComponents.Select(item => item.ComponentId).ToHashSet(StringComparer.Ordinal);
        var otherUnits = project.Stations.SelectMany(station => station.Units).Where(other => other.Id != unit.Id).ToArray();
        foreach (var marker in candidates)
        {
            // The old generated route may still refer to this marker until Write replaces it.
            if (!unusedIds.Contains(marker.Id) || !peers.Any(exit => exit.Kind == LayoutComponentKind.ExitPosition && exit.Id != marker.Id
                    && exit.MaterialConveyorId == table.RotaryStageComponentId && exit.MaterialRoute == marker.MaterialRoute
                    && !unusedIds.Contains(exit.Id))
                || layout.Groups?.Any(group => group.Root == marker.Id || group.Members.Contains(marker.Id)) == true
                || otherUnits.Any(other => other.SequenceGeneration is { } state && (state.CreatedComponents.Any(item => item.ComponentId == marker.Id)
                    || state.Baseline.Any(step => References(step, marker.Id))))
                || result.Steps.Any(step => References(step, marker.Id))
                || authoring.GetRemovalImpacts(project, [marker.Id]).Any(impact =>
                    impact.SequenceId != existing?.Id || impact.ReferenceKind > LayoutComponentRemovalReferenceKind.ExpectedTarget))
                continue;

            if (!authoring.TryRemove(project, layout, marker.Id).IsSuccess) continue;
            result.State.CreatedComponents.RemoveAll(item => item.ComponentId == marker.Id
                && item.Key.StartsWith(PlaceMarkerKeyPrefix, StringComparison.Ordinal));
            removed.Add(marker);
        }
        return removed;

        static bool References(SequenceStepDefinition step, string id) =>
            step.TargetId == id || step.ExpectedTargetId == id || step.WorkpieceComponentId == id;
    }

    private static MachineLayoutDefinition? ActiveLayout(MachineProjectDocument project) =>
        project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();

    /// <summary>
    /// 역할 실습 R1(웨이퍼, 2026-12-06) D3: 손으로 넣은 스텝 연결이 바뀌어 유닛 다시 만들기를 보류하면(IsRejected) 배치를 옮긴 뒤에도 생성 이송 대기(Delay)가
    /// 옛 거리의 값으로 남는다. 보류해도 스텝 · 연결 · 순서는 그대로 두고, 같은 Id의 생성 지연 스텝 가운데 사용자가 고치지 않은 값(지금 값 = 직전 생성 기준선 값)만
    /// 새 생성 값으로 바꾼다. 기준선도 같은 값으로 맞춰 다음 다시 만들기에서 사용자가 고친 값으로 보지 않게 한다. 바꾼 개수를 돌려준다.
    /// 실행 취소는 호출 쪽 편집 묶음이 바꾸기 전 시퀀스 · 생성 상태를 문자열로 담아 두므로 Ctrl+Z 한 번에 함께 돌아간다.
    /// </summary>
    internal static int RefreshUneditedDelays(MachineProjectDocument project, MachineUnitDefinition unit, IReadOnlyList<SequenceStepDefinition> generated)
    {
        var existing = project.Sequences.FirstOrDefault(sequence => sequence.UnitId == unit.Id);
        if (existing is null || unit.SequenceGeneration?.Baseline is not { Count: > 0 } baseline) return 0;
        static Dictionary<string, SequenceStepDefinition> Delays(IEnumerable<SequenceStepDefinition?> steps) => steps
            .Where(step => step is { Action: SequenceStepAction.Delay } && !string.IsNullOrEmpty(step.Id))
            .GroupBy(step => step!.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First()!, StringComparer.Ordinal);
        var before = Delays(baseline);
        var after = Delays(generated);
        int count = 0;
        foreach (var step in existing.Steps.Where(step => step is { Action: SequenceStepAction.Delay }))
        {
            if (!before.TryGetValue(step.Id, out var baselineStep) || !after.TryGetValue(step.Id, out var generatedStep)) continue;
            if (!string.Equals(step.Parameter, baselineStep.Parameter, StringComparison.Ordinal)
                || string.Equals(generatedStep.Parameter, baselineStep.Parameter, StringComparison.Ordinal)) continue;
            step.Parameter = generatedStep.Parameter;
            baselineStep.Parameter = generatedStep.Parameter;
            count++;
        }
        if (count == 0) return 0;
        // Write와 같이 시퀀스 객체를 새로 끼워 화면 다시 읽기가 교체를 알아보게 한다.
        project.Sequences[project.Sequences.IndexOf(existing)] = new SequenceDefinition
        {
            Id = existing.Id,
            Name = existing.Name,
            UnitId = existing.UnitId,
            WatchdogTimeoutMs = existing.WatchdogTimeoutMs,
            Steps = existing.Steps.ToList()
        };
        RecentGeneratedGraphs.Remember(project, unit.Id, baseline);
        return count;
    }

    private static void Write(MachineProjectDocument project, MachineUnitDefinition unit, SequenceDefinition? existing, UnitSequenceRegenerationResult result)
    {
        // 있던 시퀀스도 새 객체로 바꿔 끼워, 화면 다시 읽기가 참조 비교로 교체를 알아보게 한다.
        var replacement = new SequenceDefinition
        {
            Id = existing?.Id ?? NewSequenceId(project, unit.Id),
            Name = existing?.Name ?? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Sequence.UnitSequenceName"), unit.Name),
            UnitId = unit.Id,
            WatchdogTimeoutMs = existing?.WatchdogTimeoutMs ?? 0,
            Steps = result.Steps.ToList()
        };
        if (existing is null) project.Sequences.Add(replacement);
        else project.Sequences[project.Sequences.IndexOf(existing)] = replacement;

        unit.SequenceGeneration = result.State;
        RecentGeneratedGraphs.Remember(project, unit.Id, result.State.Baseline);
        if (string.IsNullOrEmpty(unit.ReceiveFromUnitId) && result.ReceiveFromUnitId is { } upstreamId) unit.ReceiveFromUnitId = upstreamId;
    }

    // SequenceEditorViewModel.AddUnitSequence와 같은 ID 규칙.
    private static string NewSequenceId(MachineProjectDocument project, string unitId)
    {
        var id = "sequence." + unitId;
        for (int ordinal = 2; project.Sequences.Any(sequence => sequence.Id == id); ordinal++) id = "sequence." + unitId + "." + ordinal;
        return id;
    }
}
