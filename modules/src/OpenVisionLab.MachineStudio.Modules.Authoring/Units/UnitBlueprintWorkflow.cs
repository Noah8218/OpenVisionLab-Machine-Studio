using System.Globalization;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Sequence.Compilation;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>바닥 구역 미리보기(시안 r43ZoneDraft): 구역 안 장치 ID, 모두 들어간 유닛, 일부만 들어간 유닛.</summary>
internal sealed record FloorZonePreview(double X0, double X1, double Y0, double Y1, IReadOnlyList<string> ComponentIds,
    IReadOnlyList<MachineUnitDefinition> FullUnits, IReadOnlyList<MachineUnitDefinition> PartialUnits);

/// <summary>
/// 역할: [장비·공정] 메뉴의 유닛 청사진 복제 · 청사진 보관 · 바닥 구역 적용을 레시피에 반영하는 곳. 계산은 UnitBlueprintCloner(Core)가 하고,
/// 여기서는 편집 가능 여부 확인, 편집 이력 한 건 확정, 확정 뒤 화면 갱신 · 알림을 호스트(MainViewModel) 대리자로 부른다.
/// 상태: 보관 청사진은 PC 설정 폴더(UnitBlueprintLibraryStore)에 두고 레시피 파일에는 쓰지 않는다. 그 밖의 상태는 두지 않는다.
/// 연관 클래스: UnitBlueprintCloneDialog · UnitBlueprintLibraryDialog · FloorZoneDialog(입력 창), LayoutAuthoringWorkspace(이력 확정).
/// </summary>
internal sealed class UnitBlueprintWorkflow
{
    private readonly Func<MachineProjectDocument> _project;
    private readonly Func<long> _revision;
    private readonly Func<string?> _preferredUnitId;
    private readonly Func<bool> _canEdit;
    private readonly Func<string, Action, bool> _applyStationChange;
    private readonly Action<string> _completeTemplateSequence;
    private readonly Action<string?, bool> _afterChange;
    private readonly Action<string> _toast;
    private readonly Action<string> _log;

    internal UnitBlueprintWorkflow(Func<MachineProjectDocument> project, Func<long> revision, Func<string?> preferredUnitId, Func<bool> canEdit,
        Func<string, Action, bool> applyStationChange, Action<string> completeTemplateSequence, Action<string?, bool> afterChange,
        Action<string> toast, Action<string> log,
        UnitBlueprintLibraryStore? store = null)
    {
        _project = project;
        _revision = revision;
        _preferredUnitId = preferredUnitId;
        _canEdit = canEdit;
        _applyStationChange = applyStationChange;
        _completeTemplateSequence = completeTemplateSequence;
        _afterChange = afterChange;
        _toast = toast;
        _log = log;
        Store = store ?? UnitBlueprintLibraryStore.CreateDefault();
    }

    public UnitBlueprintLibraryStore Store { get; }

    public MachineProjectDocument Project => _project();
    public long Revision => _revision();

    /// <summary>복제 · 보관 대상은 장치 한 대의 유닛 또는 공정 라인에서 고른 유닛이다. 유닛이 하나뿐이면 그 유닛을 쓴다.</summary>
    public MachineUnitDefinition? CurrentUnit
    {
        get
        {
            var units = Project.Stations.SelectMany(station => station.Units).ToList();
            return _preferredUnitId() is { } id && units.FirstOrDefault(unit => unit.Id == id) is { } unit ? unit
                : units.Count == 1 ? units[0] : null;
        }
    }

    /// <summary>편집할 수 없는 이유와 고치는 방법. 편집할 수 있으면 null.</summary>
    public string? EditBlockedReason => _canEdit() ? null : OpenVisionLanguageService.T("Shell.EditLockedToast");

    public string NoUnitReason => OpenVisionLanguageService.Tr("대상 유닛을 고르지 않았습니다. 위쪽 공정 라인에서 유닛을 고른 뒤 다시 여세요.");

    public UnitClonePlan PlanClone(MachineProjectDocument source, string unitId, double dx, double dy, string? stationId, IReadOnlyCollection<string>? blueprintExternalIds,
        IReadOnlyList<BlueprintLinkTarget>? blueprintExternalTargets = null, IReadOnlyDictionary<string, string>? externalMappings = null) =>
        UnitBlueprintCloner.Plan(Project, source, unitId, dx, dy, stationId, blueprintExternalIds, blueprintExternalTargets, externalMappings);

    /// <summary>[청사진 명시 복제]: 확인 · 검증을 모두 통과하면 편집 이력 한 건으로 넣는다. 실패하면 레시피를 바꾸지 않고 error에 원인 · 조치를 담는다.</summary>
    public bool TryApplyClone(UnitClonePlan plan, bool externalConfirmed, out string? error, MachineProjectDocument? templateTarget = null, bool fromLibrary = false)
    {
        error = EditBlockedReason;
        if (error is not null) return false;
        if (plan.MissingExternalReferences.Count > 0)
        {
            error = OpenVisionLanguageService.T("Blueprint.MappingRequired");
            return false;
        }
        if (plan.ExternalReferences.Count > 0 && !externalConfirmed)
        {
            error = OpenVisionLanguageService.Tr("외부 참조 확인이 필요합니다.");
            return false;
        }

        var project = Project;
        var (conflict, ruleError) = UnitBlueprintCloner.Validate(templateTarget ?? project, plan, out var preview);
        if (conflict)
        {
            error = OpenVisionLanguageService.Tr("레시피가 바뀌었습니다. 다시 미리보기 하세요.");
            return false;
        }
        if (ruleError is not null)
        {
            var device = plan.Components.FirstOrDefault(part => part.Id == ruleError.ComponentId)?.Name ?? plan.Unit.Name;
            error = templateTarget is null ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Blueprint.InvalidLayout"), device)
                : OpenVisionLanguageService.T("ProcessTemplate.Invalid");
            _log($"Unit blueprint clone rejected · {ruleError.Code}: {ruleError.Message}");
            return false;
        }

        var targets = new SequenceAuthoringTargetCatalog().BuildCompilationTargets(preview!);
        var compiler = new SequenceCompiler();
        foreach (var sequence in plan.Sequences.Where(sequence => sequence.Steps.Count > 0))
        {
            var issue = compiler.Compile(sequence, targets, plan.Unit.RepeatCount).Errors.FirstOrDefault();
            if (issue is null) continue;
            int step = sequence.Steps.FindIndex(item => item.Id == issue.StepId);
            error = templateTarget is not null ? OpenVisionLanguageService.T("ProcessTemplate.Invalid")
                : step < 0 ? OpenVisionLanguageService.T("Blueprint.InvalidSequence")
                : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Blueprint.InvalidStep"), step + 1);
            _log($"Unit blueprint clone rejected · {issue.Code}: {issue.Message}");
            return false;
        }

        var title = fromLibrary ? OpenVisionLanguageService.T("ProcessLibrary.Place") : templateTarget is null ? OpenVisionLanguageService.Tr("유닛 청사진 복제") : OpenVisionLanguageService.T("ProcessTemplate.Title");
        bool emptyTemplate = false;
        if (!_applyStationChange(title, () =>
        {
            emptyTemplate = templateTarget is not null && ProcessTemplates.IsEmpty(project);
            if (emptyTemplate) ProcessTemplates.PrepareEmpty(project);
            UnitBlueprintCloner.Apply(project, plan);
            if (emptyTemplate && project.Sequences is [{ UnitId: { } unitId }] && unitId == plan.Unit.Id)
                _completeTemplateSequence(unitId);
        }))
        {
            error = templateTarget is null ? OpenVisionLanguageService.Tr("복제를 적용하지 못했습니다. 원본은 유지됩니다.")
                : OpenVisionLanguageService.T("ProcessTemplate.Invalid");
            return false;
        }

        _afterChange(plan.Unit.Id, templateTarget is not null);
        _log($"Unit blueprint cloned · {plan.Unit.Id} · {plan.Components.Count} components · {plan.StepCount} steps · {plan.IdMap.Count} ids · external {string.Join(",", plan.ExternalReferences)}");
        var toast = templateTarget is null && !fromLibrary ? OpenVisionLanguageService.Tr("유닛을 복제했습니다 · 실행 취소 가능") : OpenVisionLanguageService.T("ProcessTemplate.Placed");
        if (emptyTemplate && project.Simulation.AutomaticRun is null && plan.Sequences.Count == 1)
            toast += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("RunCheck.Fix.UseUnitSequence"), plan.Unit.Name);
        _toast(toast);
        return true;
    }

    /// <summary>[현재 유닛 청사진 보관]: 고른 유닛을 PC 보관함에 더한다. 결과 문구(성공 · 실패 원인)를 토스트로 띄운다.</summary>
    public bool SaveCurrentUnitBlueprint()
    {
        if (CurrentUnit is not { } unit)
        {
            _toast(NoUnitReason);
            return false;
        }

        UnitBlueprintSnapshot snapshot;
        try { snapshot = UnitBlueprintCloner.Extract(Project, unit.Id); }
        catch (UnitCloneException exception)
        {
            _toast(OpenVisionLanguageService.Tr(exception.Message));
            return false;
        }

        if (Store.Add(snapshot, Project.Name, out var writeError) is not { } entry)
        {
            _toast(writeError ?? OpenVisionLanguageService.T("ProcessLibrary.WriteFailed"));
            return false;
        }

        _log($"Unit blueprint stored · {entry.Id} · {unit.Id} · {Store.FilePath}");
        _toast(OpenVisionLanguageService.T("ProcessLibrary.Saved"));
        return true;
    }

    /// <summary>
    /// 좌표 구역 안의 장치(중심 기준, 장착된 장치는 함께)와 그 결과 모두/일부 들어간 유닛. 제품(작업물)은 세지 않는다.
    /// 범위가 맞지 않으면 null과 원인 문구를 돌려준다(시안: 시작 &lt; 끝, 절댓값 10000 이하).
    /// </summary>
    public FloorZonePreview? PreviewZone(double x0, double x1, double y0, double y1, out string? error)
    {
        error = null;
        if (new[] { x0, x1, y0, y1 }.Any(value => !double.IsFinite(value) || Math.Abs(value) > 10000) || x1 <= x0 || y1 <= y0)
        {
            error = OpenVisionLanguageService.Tr("구역 좌표의 시작/끝과 범위를 확인하세요.");
            return null;
        }

        var project = Project;
        var parts = (UnitBlueprintCloner.ActiveLayout(project)?.Components ?? []).Where(part => part.Kind != LayoutComponentKind.Workpiece).ToList();
        var ids = parts.Where(part => part.Transform.X >= x0 && part.Transform.X <= x1 && part.Transform.Y >= y0 && part.Transform.Y <= y1)
            .Select(part => part.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var part in parts)
            if (part.MountedOnComponentId is { } mount && ids.Contains(mount)) ids.Add(part.Id);
        if (ids.Count == 0)
        {
            error = OpenVisionLanguageService.Tr("구역 안에 장치가 없습니다. 배치는 바뀌지 않았습니다.");
            return null;
        }

        var units = project.Stations.SelectMany(station => station.Units).ToList();
        var full = units.Where(unit => parts.Where(part => part.UnitId == unit.Id).ToList() is { Count: > 0 } own && own.All(part => ids.Contains(part.Id))).ToList();
        var partial = units.Where(unit => !full.Contains(unit) && parts.Any(part => part.UnitId == unit.Id && ids.Contains(part.Id))).ToList();
        return new FloorZonePreview(x0, x1, y0, y1, ids.ToList(), full, partial);
    }

    /// <summary>
    /// [구역 적용] · 완전 포함 유닛만 새 스테이션으로: 이름이 name인 스테이션을 만들고 모두 들어간 유닛을 옮긴다(편집 이력 한 건).
    /// 부분 유닛 · 장착 · 스텝 관계와 위치는 바꾸지 않는다. 실패하면 레시피를 바꾸지 않고 error에 원인을 담는다.
    /// </summary>
    public bool TryApplyZoneAsStation(FloorZonePreview preview, string name, out string? error)
    {
        error = EditBlockedReason;
        if (error is not null) return false;
        name = name.Trim();
        if (name.Length == 0)
        {
            error = OpenVisionLanguageService.Tr("이름을 입력하세요.");
            return false;
        }
        if (preview.FullUnits.Count == 0)
        {
            error = OpenVisionLanguageService.Tr("구역에 모두 들어간 유닛이 없어 새 스테이션을 만들 수 없습니다. 구역을 넓혀 유닛의 모든 장치가 들어가게 하세요.");
            return false;
        }

        var project = Project;
        var unitIds = preview.FullUnits.Select(unit => unit.Id).ToHashSet(StringComparer.Ordinal);
        if (!project.Stations.SelectMany(station => station.Units).Count(unit => unitIds.Contains(unit.Id)).Equals(unitIds.Count))
        {
            error = OpenVisionLanguageService.Tr("레시피가 바뀌었습니다. 다시 미리보기 하세요.");
            return false;
        }

        var stationId = NextStationId(project.Stations.Select(station => station.Id));
        var applied = _applyStationChange(OpenVisionLanguageService.Tr("유닛 구역 지정"), () =>
        {
            var station = new MachineStationDefinition { Id = stationId, Name = name };
            foreach (var source in project.Stations)
            {
                var moving = source.Units.Where(unit => unitIds.Contains(unit.Id)).ToList();
                foreach (var unit in moving) source.Units.Remove(unit);
                station.Units.AddRange(moving);
            }
            project.Stations.Add(station);
        });
        if (!applied)
        {
            error = OpenVisionLanguageService.Tr("구역을 적용하지 못했습니다. 레시피는 그대로입니다.");
            return false;
        }

        _afterChange(null, false);
        _log($"Floor zone applied as station · {stationId} · units {string.Join(",", unitIds)}");
        _toast(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("새 스테이션 {0}에 유닛 {1}개를 옮겼습니다 · 실행 취소 가능"), name, unitIds.Count));
        return true;
    }

    private static string NextStationId(IEnumerable<string> existing)
    {
        var ids = existing.ToHashSet(StringComparer.Ordinal);
        var next = 1;
        while (ids.Contains("ST-" + next.ToString("00", CultureInfo.InvariantCulture))) next++;
        return "ST-" + next.ToString("00", CultureInfo.InvariantCulture);
    }
}
