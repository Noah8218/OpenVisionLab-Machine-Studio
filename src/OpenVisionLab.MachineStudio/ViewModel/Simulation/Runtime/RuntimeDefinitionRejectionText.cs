using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 실행 준비(런타임 정의 컴파일)가 거절됐을 때 상태 줄에 보일 글. 컴파일 오류는 영어 개발자 문장과 내부 ID라 그대로 보이지 않고,
/// 정렬된 오류 목록의 첫 항목만 레시피의 이름으로 바꿔 한 문장으로 붙인다. 원문 전체는 호출한 쪽이 진단 기록에 남긴다.
/// </summary>
internal static class RuntimeDefinitionRejectionText
{
    internal static string Status(MachineProjectDocument project, RuntimeDefinitionApplicationResult result)
    {
        var head = OpenVisionLanguageService.T("Shell.Status.DefinitionInvalid");
        if (result.Outcome != RuntimeDefinitionApplicationOutcome.CompilationRejected || result.CompilationErrors.Count == 0) return head;
        return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Shell.Status.DefinitionInvalidBecause"), head, Reason(project, result.CompilationErrors[0]));
    }

    /// <summary>
    /// 실행 전 점검 · 문제 목록용: 컴파일 결과로 만든 점검 항목 가운데 전용 문구가 없는 것(코드가 "Runtime."으로 시작)에 실행 거부 알림과 같은 이유(<see cref="Reason"/>)를 결론으로 싣는다.
    /// 배치 · 시퀀스 오류처럼 전용 문구와 고칠 단추가 있는 항목은 그대로 둔다. 항목과 오류는 기술 원문(Detail)으로 짝짓는다(RunCheckItemBuilder.FromCompilationError와 같은 형식).
    /// </summary>
    internal static IReadOnlyList<RunCheckItem> WithReasons(MachineProjectDocument project, IReadOnlyList<RunCheckItem> items, IReadOnlyList<MachineProjectRuntimeCompilationError> errors)
    {
        if (errors.Count == 0) return items;
        var byDetail = new Dictionary<string, MachineProjectRuntimeCompilationError>(StringComparer.Ordinal);
        foreach (var error in errors) byDetail.TryAdd($"{error.Code}({error.TargetId ?? "project"}): {error.Message}", error);
        return items.Select(item => item.Code.StartsWith("Runtime.", StringComparison.Ordinal) && byDetail.TryGetValue(item.Detail, out var error)
            ? item with { Conclusion = Reason(project, error) } : item).ToArray();
    }

    internal static string Reason(MachineProjectDocument project, MachineProjectRuntimeCompilationError error, bool logged = true)
    {
        string T(string key) => OpenVisionLanguageService.T(key);
        string F(string key, string value) => string.Format(CultureInfo.CurrentCulture, T(key), value);
        switch (error.TargetId)
        {
            case "materialPositions":
                return MaterialPositionReason(project) ?? T("Run.Invalid.MaterialPositions");
            case "materialFlow.totalFeedCount":
                return T("Run.Invalid.TotalFeed");
            case "materialFlow.ngSampleRule":
                return T("Run.Invalid.NgSample");
        }
        var name = ScreenNames.TryTarget(project, error.TargetId);
        if (error.IsSampleLibraryError)
            return F(error.Code == MachineProjectRuntimeCompilationErrorCode.CameraSampleMismatch
                ? "Camera.Industry.MismatchForCamera" : "Camera.Industry.MissingForCamera", name ?? T("ScreenName.UnnamedDevice"));
        if (error.Code is MachineProjectRuntimeCompilationErrorCode.RuntimeConfigurationInvalid or MachineProjectRuntimeCompilationErrorCode.LayoutValidationFailed
            && project.Layouts.SelectMany(layout => layout.Components).Any(part => part.Id == error.TargetId
                && part.Kind == LayoutComponentKind.ExitPosition && string.IsNullOrWhiteSpace(part.MaterialRoute)))
            return F("RunCheck.ExitRouteMissing", name ?? T("ScreenName.UnnamedDevice"));
        if (error.Code is MachineProjectRuntimeCompilationErrorCode.SequenceCompilationFailed or MachineProjectRuntimeCompilationErrorCode.DuplicateSequenceId
            or MachineProjectRuntimeCompilationErrorCode.SubsequenceCompositionInvalid or MachineProjectRuntimeCompilationErrorCode.AutomaticSequenceIdRequired
            or MachineProjectRuntimeCompilationErrorCode.AutomaticSequenceNotFound)
            return name is null ? T("Run.Invalid.SequenceAny") : F("Run.Invalid.Sequence", name);
        return name is null ? T(logged ? "Run.Invalid.Other" : "Shell.Status.DefinitionInvalid") : F("Run.Invalid.Target", name);
    }

    // 컴파일러(MachineProjectRuntimeCompiler)의 materialPositions 검사와 같은 조건에서 걸린 첫 투입 · 배출 위치를 이름으로 짚는다.
    // 배출 로봇이 있는 유닛의 배출 위치는 컨베이어 없이 둘 수 있어 컨베이어 조건에서 뺀다. 같은 조건의 위치가 없으면(중복 등) null.
    private static string? MaterialPositionReason(MachineProjectDocument project)
    {
        var layout = project.Layouts.FirstOrDefault(item => item.Id == project.Simulation.ActiveLayoutId) ?? project.Layouts.FirstOrDefault();
        if (layout is null) return null;
        var conveyorIds = layout.Components.Where(part => part.Kind == LayoutComponentKind.Conveyor).Select(part => part.Id).ToHashSet(StringComparer.Ordinal);
        var robotUnits = layout.Components.Where(part => part.Kind == LayoutComponentKind.Robot && !string.IsNullOrEmpty(part.UnitId))
            .Select(part => part.UnitId!).ToHashSet(StringComparer.Ordinal);
        foreach (var position in layout.Components.Where(part => part.Kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition))
        {
            var name = string.IsNullOrWhiteSpace(position.Name) ? OpenVisionLanguageService.T("ScreenName.UnnamedDevice") : position.Name;
            string F(string key) => string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), name);
            if (string.IsNullOrEmpty(position.UnitId)) return F("Run.Invalid.PositionNoUnit");
            var exitOnRobotUnit = position.Kind == LayoutComponentKind.ExitPosition && robotUnits.Contains(position.UnitId);
            if (!exitOnRobotUnit && (string.IsNullOrEmpty(position.MaterialConveyorId) || !conveyorIds.Contains(position.MaterialConveyorId)))
                return F("Run.Invalid.PositionNoConveyor");
            if (position.Kind == LayoutComponentKind.ExitPosition && position.MaterialRoute is null) return F("Run.Invalid.ExitNoRoute");
        }
        return null;
    }
}
