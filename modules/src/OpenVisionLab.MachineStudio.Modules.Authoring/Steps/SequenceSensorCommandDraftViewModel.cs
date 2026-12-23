using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>"입력 시작 장치" 한 줄. 장치 하나에 입력 신호가 여럿이면(실린더 전진 · 후진 완료) 신호마다 한 줄이다.</summary>
public sealed record SensorCommandSource(string Display, LayoutComponentDefinition Part, string ChannelId);

/// <summary>"명령 대상" 한 줄. 출력 명령 채널이 있는 장치이거나(OutputChannelId) 촬영할 카메라(Camera)다.</summary>
public sealed record SensorCommandTarget(string Display, LayoutComponentDefinition Part, string? OutputChannelId, DeviceDefinition? Camera);

public enum SensorCommandKind { Capture, Off, On }

/// <summary>선택 상자 한 줄(표시 이름과 값).</summary>
public sealed record SensorCommandChoice<T>(string Name, T Value);

/// <summary>"삽입 위치" 한 줄. Anchor가 null이면 "유닛 끝"(종료 스텝 앞)이다.</summary>
public sealed record SensorCommandPosition(string Label, SequenceStepEditorItem? Anchor);

/// <summary>
/// 역할: 시안 직접 연결(r43WireSelect → r43WireDraft)의 두 창. "직접 연결 · 키보드 선택"에서 입력 장치와 명령 대상을 고르고,
/// "센서 → 명령 · 시퀀스 초안"에서 대기 상태 · 타임아웃 · 명령 · 삽입 위치 · 분기 경로를 정해 [입력 적용]으로 대기 스텝 + 명령 스텝을 넣는다.
/// 흐름: 스텝은 블록 템플릿과 같은 SequenceDraftInsertion.TryCreate → SequenceEditorViewModel.TryApplySequenceDraft로 넣어 편집 1건(Undo 1회)이 된다.
/// 상태: 연결 기록은 레시피에 따로 저장하지 않는다(저장 형식 변경 없음). 같은 연결 · 순환은 시퀀스의 "입력 대기 → 바로 다음 명령" 짝으로 판단한다.
/// 범위: 현재 유닛 시퀀스에만 넣으므로 목록은 현재 유닛 장치만 보인다. 실제 안전 인터록 · 배선 검증이 아니다.
/// 연관 클래스: SequenceSensorCommandDraftDialog(창), SequenceBlockTemplateDialogViewModel(같은 삽입 경로).
/// </summary>
public sealed class SequenceSensorCommandDraftViewModel : ViewModelBase
{
    private const double MaxTimeoutSeconds = 120;

    private readonly SequenceEditorViewModel _editor;
    private readonly IReadOnlyDictionary<string, string> _partLabels;
    private readonly IReadOnlyDictionary<string, string> _channelTags;
    private bool _isDraftStage;
    private SensorCommandSource? _selectedSource;
    private SensorCommandTarget? _selectedTarget;
    private SensorCommandChoice<bool>? _selectedWaitState;
    private SensorCommandChoice<SensorCommandKind>? _selectedCommand;
    private SensorCommandPosition? _selectedPosition;
    private SensorCommandChoice<SequenceInsertBranchPath>? _selectedRoute;
    private IReadOnlyList<SensorCommandChoice<SensorCommandKind>> _commands = [];
    private string _timeoutText = "3";
    private string _errorText = string.Empty;

    public SequenceSensorCommandDraftViewModel(SequenceEditorViewModel editor, SequenceStepEditorItem? entryAnchor = null,
        SequenceInsertBranchPath entryPath = SequenceInsertBranchPath.None)
    {
        _editor = editor;
        PrimaryCommand = new RelayCommand(_ =>
        {
            if (!IsDraftStage) TryReview();
            else if (TryApply()) CloseRequested?.Invoke();
        });
        // 시안처럼 장치는 "CV-01", 신호는 "SEN-01.det" 꼬리표로 보인다(저장 ID는 그대로).
        _partLabels = ScreenNames.LayoutPartLabels(editor.Project);
        _channelTags = DeviceDisplayTag.ForChannels(editor.Project);
        var parts = UnitParts();
        Sources = parts.SelectMany(InputSignals).ToArray();
        Targets = parts.Select(CommandTarget).OfType<SensorCommandTarget>().ToArray();
        _selectedSource = Sources.FirstOrDefault();
        _selectedTarget = Targets.FirstOrDefault();
        WaitStates = [new("ON", true), new("OFF", false)];
        _selectedWaitState = WaitStates[0];
        Routes = [new(Tr("일반 연결"), SequenceInsertBranchPath.None), new("OK", SequenceInsertBranchPath.Ok), new("NG", SequenceInsertBranchPath.Ng)];
        Positions = BuildPositions(editor.Steps);
        _selectedPosition = entryAnchor is null ? Positions[0] : Positions.FirstOrDefault(position => ReferenceEquals(position.Anchor, entryAnchor)) ?? Positions[0];
        _selectedRoute = Routes.FirstOrDefault(route => route.Value == entryPath) ?? Routes[0];
    }

    public ICommand PrimaryCommand { get; }
    internal event Action? CloseRequested;
    public IReadOnlyList<SensorCommandSource> Sources { get; }
    public IReadOnlyList<SensorCommandTarget> Targets { get; }
    public IReadOnlyList<SensorCommandChoice<bool>> WaitStates { get; }
    public IReadOnlyList<SensorCommandPosition> Positions { get; }
    public IReadOnlyList<SensorCommandChoice<SequenceInsertBranchPath>> Routes { get; }

    public bool IsDraftStage
    {
        get => _isDraftStage;
        private set
        {
            if (!SetProperty(ref _isDraftStage, value)) return;
            OnPropertyChanged(nameof(IsSelectStage));
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(PrimaryText));
            OnPropertyChanged(nameof(HeaderText));
        }
    }

    public bool IsSelectStage => !_isDraftStage;
    // 팝업 QA P2-26: 첫 단계도 메뉴 이름(센서 → 명령 · 시퀀스 초안…)으로 시작해 어느 메뉴에서 연 창인지 알 수 있게 한다.
    public string Title => Tr(_isDraftStage ? "센서 → 명령 · 시퀀스 초안" : "센서 → 명령 · 장치 고르기");
    public string PrimaryText => Tr(_isDraftStage ? "입력 적용" : "초안 검토");

    public SensorCommandSource? SelectedSource { get => _selectedSource; set { if (!_isDraftStage) SetProperty(ref _selectedSource, value); } }
    public SensorCommandTarget? SelectedTarget { get => _selectedTarget; set { if (!_isDraftStage) SetProperty(ref _selectedTarget, value); } }

    // 시안: "<b>〈입력 장치〉 [〈입력 신호〉] → 〈대상〉</b>"
    public string HeaderText => _selectedSource is { } source && _selectedTarget is { } target
        ? $"{source.Part.Name} [{_channelTags.GetValueOrDefault(source.ChannelId) ?? source.ChannelId}] → {target.Part.Name}"
        : string.Empty;

    public SensorCommandChoice<bool>? SelectedWaitState { get => _selectedWaitState; set => SetProperty(ref _selectedWaitState, value); }
    public string TimeoutText { get => _timeoutText; set => SetProperty(ref _timeoutText, value ?? string.Empty); }
    public IReadOnlyList<SensorCommandChoice<SensorCommandKind>> Commands { get => _commands; private set => SetProperty(ref _commands, value); }
    public SensorCommandChoice<SensorCommandKind>? SelectedCommand { get => _selectedCommand; set => SetProperty(ref _selectedCommand, value); }
    public SensorCommandPosition? SelectedPosition { get => _selectedPosition; set => SetProperty(ref _selectedPosition, value); }
    public SensorCommandChoice<SequenceInsertBranchPath>? SelectedRoute { get => _selectedRoute; set => SetProperty(ref _selectedRoute, value); }

    public string ErrorText { get => _errorText; private set { if (SetProperty(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => _errorText.Length > 0;

    /// <summary>[초안 검토](시안 r43WireDraft). 잘못된 조합이면 사유를 두고 고르기 단계에 머문다. 레시피는 바꾸지 않는다.</summary>
    public bool TryReview()
    {
        ErrorText = string.Empty;
        if (!_editor.CanOpenSequenceDraft()) return Fail(EditLockedText());
        if (_selectedSource is not { } source) return Fail(Tr("시작은 센서/입력 장치여야 합니다."));
        if (_selectedTarget is not { } target) return Fail(Tr("대상은 출력 명령 또는 지원 카메라여야 합니다."));
        if (source.Part.Id == target.Part.Id) return Fail(Tr("자기 참조 연결은 만들지 않습니다."));
        if (Reaches(ExistingConnections(), target.Part.Id, source.Part.Id)) return Fail(Tr("연결 그래프의 순환이 생깁니다. 기존 연결을 먼저 검토하세요."));

        Commands = target.Camera is not null
            ? [new(Tr("시뮬레이션 촬영"), SensorCommandKind.Capture)]
            : [new(Tr("출력 OFF"), SensorCommandKind.Off), new(Tr("출력 ON"), SensorCommandKind.On)];
        SelectedCommand = Commands[0];
        IsDraftStage = true;
        return true;
    }

    /// <summary>[입력 적용]. 대기 스텝 + 명령 스텝을 편집 1건으로 넣는다. 실패하면 아무것도 넣지 않고 사유를 둔 채 창을 유지한다.</summary>
    public bool TryApply()
    {
        ErrorText = string.Empty;
        if (!_isDraftStage || _selectedSource is not { } source || _selectedTarget is not { } target || _selectedCommand is not { } command
            || _selectedWaitState is not { } wait) return false;
        if (!double.TryParse(_timeoutText, NumberStyles.Float, CultureInfo.CurrentCulture, out var seconds) || !double.IsFinite(seconds)
            || seconds <= 0 || seconds > MaxTimeoutSeconds) return Fail(OpenVisionLanguageService.T("Sequence.InputError.Timeout"));
        if (ExistingConnections().Any(link => link.Source == source.Part.Id && link.Target == target.Part.Id && link.Command == command.Value && link.Value == wait.Value))
            return Fail(Tr("동일 연결이 이미 있습니다."));
        if (!_editor.CanOpenSequenceDraft()) return Fail(EditLockedText());
        if (_editor.SelectedSequence is not { } sequence) return Fail(Tr("먼저 유닛을 선택하세요."));

        var anchor = _selectedPosition?.Anchor;
        var path = anchor?.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange ? _selectedRoute?.Value ?? SequenceInsertBranchPath.None : SequenceInsertBranchPath.None;
        var steps = new List<SequenceStepDefinition>
        {
            new()
            {
                Name = string.Format(CultureInfo.CurrentCulture, Tr(wait.Value ? "{0} ON 대기" : "{0} OFF 대기"), source.Part.Name),
                Action = SequenceStepAction.WaitSignal,
                TargetId = source.ChannelId,
                Parameter = wait.Value ? "true" : "false",
                TimeoutMs = (int)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero)
            },
            command.Value == SensorCommandKind.Capture
                ? new()
                {
                    Name = UnitSequenceGenerationWorkflow.StepName("capture", target.Part.Name),
                    Action = SequenceStepAction.TriggerCamera,
                    TargetId = target.Camera!.Id,
                    Parameter = target.Camera.Camera?.NumericalInput?.RecipeName ?? "default"
                }
                : new()
                {
                    Name = command.Value == SensorCommandKind.On
                        ? UnitSequenceGenerationWorkflow.StepName("light-on", target.Part.Name)
                        : string.Format(CultureInfo.CurrentCulture, Tr("{0} 정지"), target.Part.Name),
                    Action = SequenceStepAction.SetSignal,
                    TargetId = target.OutputChannelId!,
                    Parameter = command.Value == SensorCommandKind.On ? "true" : "false"
                }
        };
        if (!SequenceDraftInsertion.TryCreate(_editor.Project, sequence, anchor?.Id, path, steps, out var plan, out var error, _editor.DraftRevision))
            return Fail(error);
        if (_editor.TryApplySequenceDraft(plan!, Tr("직접 연결 초안 적용"), Tr("연결 초안 적용됨 · Undo 가능 · 물리 인터록 검증 아님"))) return true;
        return Fail(_editor.StructuralEditStatus.Length > 0 ? _editor.StructuralEditStatus : Tr("연결을 적용하지 못했습니다. 원본은 유지됩니다."));
    }

    private bool Fail(string message)
    {
        ErrorText = message;
        return false;
    }

    private string EditLockedText() => _editor.StructuralEditStatus.Length > 0 ? _editor.StructuralEditStatus : OpenVisionLanguageService.T("Shell.EditLockedToast");

    // 현재 유닛의 장치만: 블록 템플릿과 같은 규칙(활성 배치, 없으면 배치가 하나일 때 그것)으로 배치를 찾는다.
    private IReadOnlyList<LayoutComponentDefinition> UnitParts() =>
        _editor.SelectedSequence is { UnitId: { Length: > 0 } unitId } ? SequenceDraftActions.Parts(_editor.Project, unitId) : [];

    private DeviceDefinition? Device(LayoutComponentDefinition part) => SequenceDraftActions.Device(_editor.Project, part);

    private IEnumerable<string> Channels(DeviceDefinition device, ChannelKind kind) =>
        (device.ChannelIds ?? []).Where(id => _editor.Project.Channels.Any(channel => channel.Id == id && channel.Kind == kind));

    // 시안 signalsOf의 입력 신호: 센서 감지, 실린더 전진 · 후진 완료, I/O 입력.
    private IEnumerable<SensorCommandSource> InputSignals(LayoutComponentDefinition part)
    {
        if (Device(part) is not { } device) yield break;
        if (part.Kind == LayoutComponentKind.DigitalSensor && device.Sensor?.OutputChannelId is { Length: > 0 } detect)
            yield return new($"{_partLabels.GetValueOrDefault(part.Id, part.Name)} · {Tr("감지")}", part, detect);
        if (part.Kind == LayoutComponentKind.PneumaticCylinder && device.Cylinder is { } cylinder)
        {
            if (cylinder.ExtendedSensorChannelId is { Length: > 0 } extended) yield return new($"{_partLabels.GetValueOrDefault(part.Id, part.Name)} · {Tr("전진 완료")}", part, extended);
            if (cylinder.RetractedSensorChannelId is { Length: > 0 } retracted) yield return new($"{_partLabels.GetValueOrDefault(part.Id, part.Name)} · {Tr("후진 완료")}", part, retracted);
        }
        if (part.Kind == LayoutComponentKind.DigitalIo)
            foreach (var input in Channels(device, ChannelKind.DigitalInput)) yield return new($"{_partLabels.GetValueOrDefault(part.Id, part.Name)} · {Tr("입력")}", part, input);
    }

    // 시안 r43WireSelect의 명령 대상: 출력 신호가 있는 장치(컨베이어 실행 · 실린더 전진 명령 · I/O 출력)와 카메라.
    private SensorCommandTarget? CommandTarget(LayoutComponentDefinition part)
    {
        if (Device(part) is not { } device) return null;
        string display = _partLabels.GetValueOrDefault(part.Id, part.Name);
        if (part.Kind == LayoutComponentKind.Camera && device.Camera is not null) return new(display, part, null, device);
        string? output = part.Kind switch
        {
            LayoutComponentKind.Conveyor => device.Conveyor?.RunCommandChannelId,
            LayoutComponentKind.PneumaticCylinder => device.Cylinder?.ExtendCommandChannelId,
            LayoutComponentKind.DigitalIo => Channels(device, ChannelKind.DigitalOutput).FirstOrDefault(),
            _ => null
        };
        return output is { Length: > 0 } ? new(display, part, output, null) : null;
    }

    private sealed record Connection(string Source, string Target, SensorCommandKind Command, bool Value);

    // 시퀀스에서 "입력 대기 → 바로 다음 명령" 짝을 연결로 본다(시안은 r43Wires 기록을 쓰지만 저장 형식을 늘리지 않으려고 스텝에서 읽는다).
    private IReadOnlyList<Connection> ExistingConnections()
    {
        if (_editor.SelectedSequence is not { } sequence) return [];
        var parts = UnitParts();
        var inputOwner = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var signal in parts.SelectMany(InputSignals)) inputOwner.TryAdd(signal.ChannelId, signal.Part.Id);
        var commandOwner = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var target in parts.Select(CommandTarget).OfType<SensorCommandTarget>())
            commandOwner.TryAdd(target.Camera?.Id ?? target.OutputChannelId!, target.Part.Id);

        var links = new List<Connection>();
        var steps = sequence.Steps;
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step.Action != SequenceStepAction.WaitSignal || !inputOwner.TryGetValue(step.TargetId, out var source)) continue;
            var next = step.NextStepId is { Length: > 0 } nextId ? steps.FirstOrDefault(candidate => candidate.Id == nextId) : i + 1 < steps.Count ? steps[i + 1] : null;
            if (next is null || !commandOwner.TryGetValue(next.TargetId, out var target)) continue;
            SensorCommandKind? kind = next.Action switch
            {
                SequenceStepAction.TriggerCamera => SensorCommandKind.Capture,
                SequenceStepAction.SetSignal => string.Equals(next.Parameter?.Trim(), "true", StringComparison.OrdinalIgnoreCase) ? SensorCommandKind.On : SensorCommandKind.Off,
                _ => null
            };
            if (kind is { } command) links.Add(new(source, target, command, string.Equals(step.Parameter?.Trim(), "true", StringComparison.OrdinalIgnoreCase)));
        }
        return links;
    }

    private static bool Reaches(IReadOnlyList<Connection> links, string from, string to)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(from);
        while (pending.Count > 0)
        {
            var id = pending.Pop();
            if (id == to) return true;
            if (!seen.Add(id)) continue;
            foreach (var link in links.Where(link => link.Source == id)) pending.Push(link.Target);
        }
        return false;
    }

    // 시안 "삽입 위치": "유닛 끝" + "N. 이름". 종료 스텝 뒤에는 넣을 수 없어 뺀다.
    private static IReadOnlyList<SensorCommandPosition> BuildPositions(IReadOnlyList<SequenceStepEditorItem> steps)
    {
        var positions = new List<SensorCommandPosition> { new(Tr("유닛 끝"), null) };
        for (int index = 0; index < steps.Count; index++)
        {
            if (steps[index].Action is SequenceStepAction.Complete or SequenceStepAction.None) continue;
            positions.Add(new($"{index + 1}. {steps[index].DisplayName}", steps[index]));
        }
        return positions;
    }

    private static string Tr(string korean) => OpenVisionLanguageService.Tr(korean);
}
