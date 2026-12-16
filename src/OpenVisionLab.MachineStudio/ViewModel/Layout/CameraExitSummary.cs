using System.Globalization;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>선택한 카메라의 판정부터 배출까지 연결이 분명한 경우에만 배출 위치 이름을 표시한다.</summary>
public sealed record CameraExitSummary(string Ok, string Ng, bool CanSeparate)
{
    internal static CameraExitSummary? Read(MachineProjectDocument project, MachineLayoutDefinition layout, LayoutComponentDefinition camera)
    {
        if (camera.Kind != LayoutComponentKind.Camera || camera.UnitId is not { Length: > 0 } unitId
            || camera.BehaviorBindingId is not { Length: > 0 } deviceId
            || project.Devices.FirstOrDefault(d => d.Id == deviceId)?.Camera is not { } definition
            || definition.Inspection?.Provider == CameraInspectionProvider.None) return null;

        var parts = layout.Components.Where(p => p.UnitId == unitId).ToList();
        if (!parts.Any(p => p.Kind == LayoutComponentKind.Conveyor)) return null;
        var exits = parts.Where(p => p.Kind == LayoutComponentKind.ExitPosition).ToList();
        var sequences = project.Sequences.Where(s => s.UnitId == unitId).ToList();
        var steps = sequences.Count == 1 ? sequences[0].Steps : [];
        var ok = Follow("OK");
        var ng = Follow("NG");
        var shared = ok is not null && ok == ng;
        // 공통 배출로 지정한 위치는 분리 대상이 아니다. 자동 생성으로 연결했던 OK 전용 한 곳만 복구한다.
        var canSeparate = shared && exits.Count == 1 && ok!.MaterialRoute == "OK"
            && parts.Count(p => p.Kind == LayoutComponentKind.Conveyor) == 1
            && parts.Count(p => p.Kind == LayoutComponentKind.Camera) == 1
            && LibraryDefaultSteps.AutoConnect && LibraryDefaultSteps.Untouched(project, unitId)
            && RunCheckItemBuilder.NoNgPathOkExit(project, unitId) == ok;
        string Label(LayoutComponentDefinition? exit) => exit?.Name is { Length: > 0 } name ? name
            : OpenVisionLanguageService.T(exits.Count == 0 ? "CameraExit.Missing" : "CameraExit.Check");
        return new(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("CameraExit.Ok"), Label(ok)),
            string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(shared ? "CameraExit.Shared" : "CameraExit.Ng"), Label(ng)), canSeparate);

        LayoutComponentDefinition? Follow(string verdict)
        {
            bool judged = false;
            for (int i = 0, visited = 0; i >= 0 && i < steps.Count && visited < steps.Count; visited++)
            {
                var step = steps[i];
                var next = step.NextStepId;
                switch (step.Action)
                {
                    case SequenceStepAction.WaitVisionResult:
                        if (judged || step.TargetId != deviceId) return null;
                        judged = true;
                        if (verdict == "NG") next = step.FailureStepId;
                        break;
                    case SequenceStepAction.BranchInspection:
                        if (!judged || step.TargetId != unitId) return null;
                        if (verdict == "NG") next = step.FailureStepId;
                        break;
                    case SequenceStepAction.EjectUnitWorkpiece:
                        if (!judged) return null;
                        if (step.TargetId != unitId) return exits.FirstOrDefault(e => e.Id == step.TargetId);
                        var route = step.Parameter == "auto" ? verdict : step.Parameter;
                        var targets = exits.Where(e => e.MaterialRoute == route).ToList();
                        if (targets.Count == 1) return targets[0];
                        return exits.Count == 1 && step.Parameter == "auto" && exits[0].MaterialRoute is "OK" or "COMMON" or "auto" or null
                            ? exits[0] : null;
                    case SequenceStepAction.Complete or SequenceStepAction.TransferUnitWorkpiece or SequenceStepAction.CallSubsequence
                        or SequenceStepAction.Loop or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange:
                        return null;
                }
                i = string.IsNullOrEmpty(next) ? i + 1 : steps.FindIndex(s => s.Id == next);
            }
            return null;
        }
    }
}
