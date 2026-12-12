using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

public enum IdPreviewEntryKind { Step, Case }

/// <summary>미리보기의 항목 하나. Step이면 (SequenceId, Id)=시퀀스·스텝 id, Case이면 Id=검증 항목 번호(TC-001).</summary>
public sealed record IdPreviewEntry(IdPreviewEntryKind Kind, string Caption, string Id, string? SequenceId = null);

public sealed record IdPreviewRow(string Label, string Value);

/// <summary>미리보기에 쓰는 검증 항목 요약. 대상 id는 레이아웃 구성요소 id이거나 장치 id다.</summary>
public sealed record IdPreviewCase(string Id, string? TargetId, string Title);

/// <summary>스텝 · 장치 ID 호버 미리보기 창이 그리는 값. 읽기 전용이며 프로젝트 문서를 바꾸지 않는다.</summary>
public sealed class IdPreviewModel
{
    public required string Title { get; init; }
    public IReadOnlyList<IdPreviewRow> Rows { get; init; } = [];
    /// <summary>"쓰는 곳 · 스텝 N · 검증 M" 머리글. 스텝 미리보기에는 없다.</summary>
    public string? UsesHeader { get; init; }
    public IReadOnlyList<IdPreviewEntry> Entries { get; init; } = [];
    public string? MoreText { get; init; }
    public bool HasUses => UsesHeader is not null;
    public bool HasMore => !string.IsNullOrEmpty(MoreText);
    public bool HasRows => Rows.Count > 0;
    /// <summary>항목을 누르면 호스트가 기존 이동(시퀀스 스텝 선택 · 검증 항목 선택)을 부른다.</summary>
    public ICommand? OpenCommand { get; init; }
}

/// <summary>
/// 역할: ID 텍스트(스텝 S-03, 장치 SEN-01, 축 AX-01)에 마우스를 올렸을 때 뜨는 미리보기와 "쓰는 곳"을 현재 프로젝트에서 만든다.
/// 키 형식: <c>step:시퀀스id/스텝id</c>, <c>device:장치id</c>, <c>axis:축id</c>, <c>tag:SEN-01</c>(화면에 보이는 꼬리표).
/// 한계: 꼬리표(SEN-01 등)는 project.Devices 순서로 매기는 표시용 값이라 <c>tag:</c>는 지금 프로젝트 기준으로만 풀린다.
/// </summary>
public static class IdUsageService
{
    private const int MaxEntries = 8;

    private static string T(string key, string fallback) => OpenVisionLanguageService.T(key, fallback, fallback);

    public static string StepKey(string sequenceId, string stepId) => $"step:{sequenceId}/{stepId}";
    public static string DeviceKey(string deviceId) => $"device:{deviceId}";
    public static string TagKey(string tag) => $"tag:{tag}";

    public static IdPreviewModel? Resolve(string? key, MachineProjectDocument? project, IReadOnlyList<IdPreviewCase> cases, ICommand? open = null)
    {
        if (project is null || string.IsNullOrEmpty(key)) return null;
        var separator = key.IndexOf(':');
        if (separator <= 0) return null;
        var kind = key[..separator];
        var value = key[(separator + 1)..];
        return kind switch
        {
            "step" => ResolveStep(value, project, open),
            "device" => ResolveDevice(value, project, cases, open),
            "axis" => ResolveAxis(value, project, cases, open),
            "tag" => ResolveTag(value, project, cases, open),
            _ => null
        };
    }

    private static string StepLabel(SequenceDefinition sequence, SequenceStepDefinition step) =>
        $"S-{sequence.Steps.IndexOf(step) + 1:00}";

    private static string StepName(SequenceDefinition sequence, SequenceStepDefinition step) =>
        OpenVisionLanguageService.TUserText("sequence", $"{sequence.Id}.step.{step.Id}.name", step.Name);

    private static string ActionText(SequenceStepDefinition step)
    {
        var action = step.Action;
        if (action == SequenceStepAction.SetSignal && bool.TryParse(step.Parameter, out var on))
            return OpenVisionLanguageService.T(on ? "R24.OutputOn" : "R24.OutputOff");
        var key = action is SequenceStepAction.MoveAxis or SequenceStepAction.TriggerCamera or SequenceStepAction.BranchInspection
            or SequenceStepAction.IfSignal or SequenceStepAction.Loop ? $"Seq.Kind.{action}" : $"Sequence.Action.{action}";
        return OpenVisionLanguageService.T(key, action.ToString(), action.ToString());
    }

    private static IdPreviewModel? ResolveStep(string value, MachineProjectDocument project, ICommand? open)
    {
        var slash = value.IndexOf('/');
        if (slash <= 0) return null;
        var sequence = project.Sequences.FirstOrDefault(candidate => candidate.Id == value[..slash]);
        var step = sequence?.Steps.FirstOrDefault(candidate => candidate.Id == value[(slash + 1)..]);
        if (sequence is null || step is null) return null;

        var rows = new List<IdPreviewRow>
        {
            new(T("IdPreview.Row.Sequence", "시퀀스"), string.IsNullOrWhiteSpace(sequence.Name) ? sequence.Id : sequence.Name),
            new(T("IdPreview.Row.Action", "동작"), ActionText(step))
        };
        if (!string.IsNullOrEmpty(sequence.UnitId)) rows.Insert(0, new(T("IdPreview.Row.Unit", "유닛"), sequence.UnitId));
        if (!string.IsNullOrEmpty(step.TargetId)) rows.Add(new(T("IdPreview.Row.Target", "대상"), TargetLabel(project, step.TargetId)));
        if (step.TimeoutMs > 0)
            rows.Add(new(T("IdPreview.Row.Timeout", "제한 시간"), (step.TimeoutMs / 1000.0).ToString("0.###", CultureInfo.CurrentCulture) + " s"));
        return new IdPreviewModel
        {
            Title = $"{StepLabel(sequence, step)} · {StepName(sequence, step)}",
            Rows = rows,
            Entries = [new(IdPreviewEntryKind.Step, T("IdPreview.OpenInSequence", "시퀀스에서 열기"), step.Id, sequence.Id)],
            OpenCommand = open
        };
    }

    private static string TargetLabel(MachineProjectDocument project, string targetId)
    {
        var channelTags = DeviceDisplayTag.ForChannels(project);
        if (channelTags.TryGetValue(targetId, out var channelTag)) return channelTag;
        var deviceTags = DeviceDisplayTag.ForDevices(project);
        if (deviceTags.TryGetValue(targetId, out var deviceTag)) return deviceTag;
        if (DeviceDisplayTag.ForAxis(project, targetId) is { Length: > 0 } axisTag) return axisTag;
        // 태그가 없는 대상(배치 부품 · 유닛 · 시퀀스)은 대상 ID 대신 화면 이름(사용자 지시 2026-12-03).
        return ScreenNames.TryTarget(project, targetId) ?? OpenVisionLanguageService.T("ScreenName.UnknownDevice");
    }

    private static IdPreviewModel? ResolveTag(string tag, MachineProjectDocument project, IReadOnlyList<IdPreviewCase> cases, ICommand? open)
    {
        var deviceId = DeviceDisplayTag.ForDevices(project).FirstOrDefault(pair => pair.Value == tag).Key;
        if (deviceId is not null) return ResolveDevice(deviceId, project, cases, open);
        var axisIndex = tag.StartsWith("AX-", StringComparison.Ordinal) && int.TryParse(tag.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number - 1 : -1;
        return axisIndex >= 0 && axisIndex < project.Axes.Count ? ResolveAxis(project.Axes[axisIndex].Id, project, cases, open) : null;
    }

    private static IdPreviewModel? ResolveDevice(string deviceId, MachineProjectDocument project, IReadOnlyList<IdPreviewCase> cases, ICommand? open)
    {
        var device = project.Devices.FirstOrDefault(candidate => candidate.Id == deviceId)
            ?? project.Devices.FirstOrDefault(candidate => project.Layouts.SelectMany(layout => layout.Components).Any(part => part.Id == deviceId && part.BehaviorBindingId == candidate.Id));
        if (device is null) return null;
        var tag = DeviceDisplayTag.ForDevices(project).GetValueOrDefault(device.Id, device.Id);
        var components = project.Layouts.SelectMany(layout => layout.Components).Where(part => part.BehaviorBindingId == device.Id).ToList();
        var ids = new HashSet<string>(device.ChannelIds, StringComparer.Ordinal) { device.Id };
        foreach (var part in components) ids.Add(part.Id);
        var rows = new List<IdPreviewRow>();
        if (components.Select(part => part.UnitId).FirstOrDefault(unit => !string.IsNullOrEmpty(unit)) is { } unitId)
            rows.Add(new(T("IdPreview.Row.Unit", "유닛"), unitId));
        return WithUses($"{tag} · {device.Name}", rows, ids, project, cases, open);
    }

    private static IdPreviewModel? ResolveAxis(string axisId, MachineProjectDocument project, IReadOnlyList<IdPreviewCase> cases, ICommand? open)
    {
        var index = project.Axes.FindIndex(candidate => candidate.Id == axisId);
        if (index < 0) return null;
        var axis = project.Axes[index];
        var ids = new HashSet<string>(StringComparer.Ordinal) { axis.Id };
        var components = project.Layouts.SelectMany(layout => layout.Components).Where(part => part.BehaviorBindingId == axis.Id).ToList();
        foreach (var part in components) ids.Add(part.Id);
        var rows = new List<IdPreviewRow>();
        if (components.Select(part => part.UnitId).FirstOrDefault(unit => !string.IsNullOrEmpty(unit)) is { } unitId)
            rows.Add(new(T("IdPreview.Row.Unit", "유닛"), unitId));
        return WithUses($"{DeviceDisplayTag.ForAxis(project, axis.Id)} · {axis.Name}", rows, ids, project, cases, open);
    }

    // targets: 장치 · 채널 · 축 · 구성요소 id. 스텝 TargetId와 검증 항목 TargetId(구성요소 id)가 서로 다른 체계라 한 집합으로 함께 대조한다.
    private static IdPreviewModel WithUses(string title, IReadOnlyList<IdPreviewRow> rows, HashSet<string> targets,
        MachineProjectDocument project, IReadOnlyList<IdPreviewCase> cases, ICommand? open)
    {
        var steps = new List<IdPreviewEntry>();
        foreach (var sequence in project.Sequences)
            foreach (var step in sequence.Steps)
            {
                if (step.Action is SequenceStepAction.Complete or SequenceStepAction.None) continue;
                if (!targets.Contains(step.TargetId) && (step.WorkpieceComponentId is not { Length: > 0 } workpiece || !targets.Contains(workpiece))) continue;
                steps.Add(new(IdPreviewEntryKind.Step, $"{sequence.UnitId ?? sequence.Id} {StepLabel(sequence, step)} {StepName(sequence, step)}", step.Id, sequence.Id));
            }
        var matchedCases = cases.Where(item => item.TargetId is { Length: > 0 } target && targets.Contains(target)).ToList();

        var entries = steps.Take(MaxEntries).ToList();
        entries.AddRange(matchedCases.Take(MaxEntries).Select(item => new IdPreviewEntry(IdPreviewEntryKind.Case, $"{item.Id} · {item.Title}", item.Id)));
        var hidden = Math.Max(0, steps.Count - MaxEntries) + Math.Max(0, matchedCases.Count - MaxEntries);
        return new IdPreviewModel
        {
            Title = title,
            Rows = rows,
            UsesHeader = string.Format(CultureInfo.CurrentCulture, T("IdPreview.Uses", "쓰는 곳 · 스텝 {0} · 검증 {1}"), steps.Count, matchedCases.Count),
            Entries = entries,
            MoreText = hidden > 0 ? string.Format(CultureInfo.CurrentCulture, T("IdPreview.More", "외 {0}개"), hidden) : null,
            OpenCommand = open
        };
    }
}

/// <summary>
/// 역할: <c>IdPreview.Key</c> 부착 속성이 쓰는 연결점. MainViewModel이 현재 프로젝트 · 검증 항목 · 이동 동작을 넘겨 한 번 등록한다.
/// 상태: 창 하나에 호스트 하나라는 가정의 정적 등록이며, 등록이 없으면 호버해도 아무것도 뜨지 않는다.
/// </summary>
public sealed class IdPreviewHost
{
    private readonly Func<MachineProjectDocument?> _project;
    private readonly Func<IReadOnlyList<IdPreviewCase>> _cases;
    private readonly RelayCommand _open;

    public IdPreviewHost(Func<MachineProjectDocument?> project, Func<IReadOnlyList<IdPreviewCase>> cases, Action<IdPreviewEntry> open)
    {
        _project = project;
        _cases = cases;
        _open = new RelayCommand(parameter => { if (parameter is IdPreviewEntry entry) open(entry); }, useCommandManagerRequery: false);
    }

    public static IdPreviewHost? Current { get; set; }

    public IdPreviewModel? Resolve(string key) => IdUsageService.Resolve(key, _project(), _cases(), _open);
}
