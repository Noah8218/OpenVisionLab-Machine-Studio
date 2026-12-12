using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.MachineStudio.ViewModel;
using OpenVisionLab.Machine.Sequence.Runtime;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>실행 중인 유닛 하나의 장면 표시 대상. TargetId가 없으면(가지 판정 스텝 · 대상 없는 스텝) 그 유닛의 제품 위에 둔다.</summary>
internal readonly record struct SceneExecutionTarget(string UnitId, int StepNumber, string? TargetId);

/// <summary>
/// 실행 중 장면 표시(시안 executionSceneMarks, R386 · R5I5 · r386Fix): 실행 중인 유닛마다 지금 스텝의 대상 장치 윗면 위 15 mm에
/// 반지름 16 px 점선 원과 "실행 U-01 · 스텝 03"(따라보기 중이면 " · 따라보기")을 단다. 실행 중일 때만 보이고 보관 장면에는 없다.
/// 2D(MachineSceneViewport)와 3D(MachineScene3DViewport)가 대상 · 문구 · 글자 자리 규칙을 함께 쓰고, 그리기만 각자 한다.
/// </summary>
internal static class SceneExecutionMarks
{
    // 시안 .execution-mark circle{fill:var(--n2);fill-opacity:.22;stroke:#1e6bb7;stroke-width:2.5;stroke-dasharray:5 3}, r=16
    public const double RingRadius = 16, RingStrokeThickness = 2.5, FillOpacity = 0.22;
    public static readonly double[] RingDash = [5, 3];
    // 시안 .execution-mark text{font-size:12px;font-weight:700;fill:#1a5b9b;stroke:var(--n0);stroke-width:3px;paint-order:stroke}
    public const double FontSize = 12, HaloThickness = 3;
    public static readonly Color RingColor = Color.FromRgb(0x1E, 0x6B, 0xB7);
    public static readonly Color TextColor = Color.FromRgb(0x1A, 0x5B, 0x9B);
    /// <summary>원 중심이 대상 장치 윗면에서 위로 떨어진 거리(mm, 시안 g.y1 + 15 · 제품 w.height + 95 = 벨트 80 + 높이 + 15).</summary>
    public const double TargetLiftMm = 15;
    public const string FillTokenKey = "Ovl.n2";
    public const string HaloTokenKey = "Ovl.n0";

    /// <summary>실행 중(Running)인 실행마다 유닛 · 스텝 번호(1부터) · 대상 id를 뽑는다. 같은 유닛이 둘 이상이면 처음 것만 쓴다.</summary>
    public static IReadOnlyList<SceneExecutionTarget> GetTargets(SimulationSnapshot? snapshot, IEnumerable<SequenceDefinition>? sequences)
    {
        if (snapshot is null || snapshot.Sequences.Count == 0) return [];
        List<SceneExecutionTarget>? targets = null;
        HashSet<string>? seen = null;
        foreach (var execution in snapshot.Sequences)
        {
            if (execution.Status != SequenceExecutionStatus.Running) continue;
            var unitId = execution.UnitId ?? sequences?.FirstOrDefault(sequence => sequence.Id == execution.SequenceId)?.UnitId;
            if (string.IsNullOrEmpty(unitId) || !(seen ??= new(StringComparer.Ordinal)).Add(unitId)) continue;
            var activeId = execution.ActiveSequenceId ?? execution.SequenceId;
            var active = sequences?.FirstOrDefault(sequence => sequence.Id == activeId);
            var index = active?.Steps.FindIndex(step => step.Id == execution.CurrentStepId) ?? -1;
            if (index < 0) index = execution.CurrentStepIndex;
            if (index < 0) continue;
            var step = active is not null && index < active.Steps.Count ? active.Steps[index] : null;
            // 따라보기 대상 규칙(ApplyFollowing)과 같이 가지 판정 스텝은 장치 대신 제품을 가리킨다.
            var targetId = step is null || step.Action == SequenceStepAction.BranchInspection ? null
                : !string.IsNullOrEmpty(step.WorkpieceComponentId) ? step.WorkpieceComponentId
                : string.IsNullOrEmpty(step.TargetId) ? null : step.TargetId;
            (targets ??= []).Add(new SceneExecutionTarget(unitId, index + 1, targetId));
        }

        return targets ?? (IReadOnlyList<SceneExecutionTarget>)[];
    }

    /// <summary>시안 문구 "실행 U-01 · 스텝 03", 따라보기 중인 유닛이면 " · 따라보기"를 붙인다(스텝 번호는 두 자리, 시퀀스 카드와 같은 꼴).</summary>
    /// <param name="unitLabel">유닛 이름(<see cref="UnitLabel"/>). 유닛 ID는 내부 키라 넣지 않는다.</param>
    public static string Text(string unitLabel, int stepNumber, bool following)
    {
        var text = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("실행 {0} · 스텝 {1}"), unitLabel, stepNumber.ToString("00", CultureInfo.InvariantCulture));
        return following ? text + " · " + OpenVisionLanguageService.Tr("따라보기") : text;
    }

    /// <summary>표지의 유닛 글: 레시피 유닛 이름, 이름이 없으면 "유닛 N"(라인 순서). 유닛 목록을 모르면 시퀀스에 나온 유닛 순서로 번호를 단다(사용자 지시 2026-12-03, 내부 키 노출 금지).</summary>
    public static string UnitLabel(IEnumerable<MachineUnitDefinition>? units, IEnumerable<SequenceDefinition>? sequences, string unitId)
    {
        var list = units as IReadOnlyList<MachineUnitDefinition> ?? units?.ToArray() ?? [];
        for (int index = 0; index < list.Count; index++)
            if (list[index].Id == unitId) return ScreenNames.UnitLabel(list[index], index);
        var order = (sequences ?? []).Select(sequence => sequence.UnitId).Where(id => !string.IsNullOrEmpty(id)).Distinct(StringComparer.Ordinal).ToList();
        var position = order.IndexOf(unitId);
        return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("ScreenName.UnnamedUnit"), position < 0 ? order.Count + 1 : position + 1);
    }

    /// <summary>
    /// 글자 자리 후보(시안 r386Fix): 원 위(글자 기준선 = 중심 − 23, 가운데) → 원 아래(기준선 + 30) → 원 오른쪽(왼쪽 끝 = 중심 + 22, 기준선 + 4) → 원 왼쪽(오른쪽 끝 = 중심 − 22).
    /// baseline은 글자 위 끝에서 기준선까지 거리다.
    /// </summary>
    public static Rect[] TextCandidates(Point center, Size size, double baseline) =>
    [
        new Rect(center.X - size.Width / 2, center.Y - 23 - baseline, size.Width, size.Height),
        new Rect(center.X - size.Width / 2, center.Y + 30 - baseline, size.Width, size.Height),
        new Rect(center.X + 22, center.Y + 4 - baseline, size.Width, size.Height),
        new Rect(center.X - 22 - size.Width, center.Y + 4 - baseline, size.Width, size.Height)
    ];

    /// <summary>
    /// 글자색: 후광(Ovl.n0)이 어두운 테마에서는 고정 글자색도 어두워 읽기 어렵다. 시안 R5S26과 같이 글자색을 흰색 쪽으로 60 % 밝힌다.
    /// </summary>
    public static Color ResolveTextColor(Color halo)
    {
        static double Luma(Color color) => (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255;
        if (Luma(halo) >= 0.5 || Luma(TextColor) >= 0.5) return TextColor;
        static byte Lift(byte value) => (byte)Math.Round(value + (255 - value) * 0.6);
        return Color.FromRgb(Lift(TextColor.R), Lift(TextColor.G), Lift(TextColor.B));
    }
}
