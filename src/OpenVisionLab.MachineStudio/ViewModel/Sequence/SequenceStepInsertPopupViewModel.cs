using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>팝업의 동작 단추 하나. Build는 새 스텝 Id를 받아 스텝 1개를 만든다.</summary>
/// <summary>BuildSteps(첫 스텝 번호)가 있으면 여러 스텝 한 묶음(로봇 동작). Build는 그 첫 스텝이다.</summary>
public sealed record StepInsertAction(string Label, Func<string, SequenceStepDefinition>? Build, Func<int, IReadOnlyList<SequenceStepDefinition>>? BuildSteps = null, Func<string, SequenceStepDefinition>? TowerRedOff = null)
{
    internal Func<string, (IReadOnlyList<SequenceStepDefinition> Steps, string Error)>? PrepareSteps { get; init; }
}

/// <summary>"연결을 선택하세요" 목록의 한 줄: 스텝마다 "〈이름〉 뒤", 판정 분기 스텝은 "〈이름〉 · OK"/"· NG".</summary>
public sealed record BranchPathOption(string Label, string StepId, SequenceInsertBranchPath Path)
{
    // 목록 항목의 접근성 이름은 항목의 ToString이다(DisplayMemberPath만으로는 바뀌지 않는다). record 기본 ToString은 "BranchPathOption { … }"라 화면 글을 돌려준다.
    public override string ToString() => Label;
}

/// <summary>"1. 현재 유닛의 장치" 한 줄. Notice는 동작을 만들 수 없는 이유(없으면 빈 문자열).</summary>
public sealed record StepInsertDevice(string Kind, string Name, IReadOnlyList<StepInsertAction> Actions, string Notice = "", bool IsPusher = false, IReadOnlyList<string>? TargetIds = null, string? ComponentId = null, double? AxisHomePosition = null)
{
    public string DisplayName => $"{Kind} · {Name}";
    // 장치 목록 항목의 접근성 이름(역할 실습 R1: "StepInsertDevice { Kind = … }"가 읽혔다). 화면에 보이는 글과 같게 둔다.
    public override string ToString() => DisplayName;
}

/// <summary>
/// Gets supported device actions for the current unit and inserts the selected action on its chosen branch as one edit.
/// </summary>
public sealed class SequenceStepInsertPopupViewModel : ViewModelBase
{
    private readonly SequenceEditorViewModel _editor;
    private readonly Action<string>? _showTowerRedWithoutBranch;
    private SequenceStepEditorItem? _anchor;
    private StepInsertDevice? _selectedDevice;
    private string _errorText = string.Empty;
    private string _axisTargetText = string.Empty;
    private SequenceInsertBranchPath _branchPath;
    private BranchPathOption? _selectedBranchOption;

    public SequenceStepInsertPopupViewModel(SequenceEditorViewModel editor, SequenceStepEditorItem? anchor, ICommand? addBranchCommand = null,
        string? preselectTargetId = null, Action<string>? showTowerRedWithoutBranch = null)
    {
        AddBranchCommand = addBranchCommand;
        _showTowerRedWithoutBranch = showTowerRedWithoutBranch;
        _editor = editor;
        _anchor = anchor;
        // spec5:877 분기가 있는데 위치가 정해지지 않았거나 분기 스텝에서 눌렀을 때만 "연결을 선택하세요" 목록을 보인다.
        ShowConnectionList = anchor is { Action: SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange } || (anchor is null && HasBranch);
        BranchOptions = BuildBranchOptions();
        Devices = editor.SelectedSequence is { } selected ? BuildDevices(editor.Project, selected) : [];
        // R5ZB4: 대상 칸 [+ 스텝]은 그 스텝의 대상 id가 든 장치를 미리 고른다. 못 찾으면 첫 장치.
        _selectedDevice = (preselectTargetId is { Length: > 0 } ? Devices.FirstOrDefault(device => device.ComponentId == preselectTargetId || device.TargetIds?.Contains(preselectTargetId) == true) : null) ?? Devices.FirstOrDefault();
        ResetAxisTarget();
        DelayAction = new StepInsertAction(T("Seq.Insert.Delay"), id => new SequenceStepDefinition { Id = id, Name = T("Seq.Insert.Delay"), Action = SequenceStepAction.Delay, Parameter = "1" });
        LoopAction = new StepInsertAction(T("Seq.Insert.Loop"), id => new SequenceStepDefinition { Id = id, Name = T("Seq.Kind.Loop"), Action = SequenceStepAction.Loop, Parameter = "2" });
        OpenCycleDraftCommand = new RelayCommand(_ =>
        {
            if (CanOfferCycleDraft) CycleDraftRequested?.Invoke();
        });
        OpenBlockTemplateCommand = new RelayCommand(_ => RequestDraft(StepDraftKind.BlockTemplate));
        OpenSensorCommandDraftCommand = new RelayCommand(_ => RequestDraft(StepDraftKind.SensorCommand));
        InsertCommand = new RelayCommand(parameter => { if (parameter is StepInsertAction action) Insert(action); });
    }

    public string Title => T("Seq.Insert.Title");
    public string DevicesHeading => T("Seq.Insert.Devices");
    public string NoteText => T("Seq.Insert.Note");
    public IReadOnlyList<StepInsertDevice> Devices { get; }
    public StepInsertAction DelayAction { get; }
    public StepInsertAction LoopAction { get; }
    public ICommand InsertCommand { get; }
    public ICommand OpenCycleDraftCommand { get; }
    public ICommand OpenBlockTemplateCommand { get; }
    public ICommand OpenSensorCommandDraftCommand { get; }
    internal event Action? CycleDraftRequested;
    internal event Action<StepDraftKind>? DraftRequested;
    public bool Succeeded { get; private set; }
    /// <summary>정해진 값(시간 대기 1 s · 반복 2회)으로 넣은 스텝의 Id. 창을 연 보기가 닫힌 뒤 그 스텝의 편집 칸을 열어 값을 고치게 한다. 그 밖의 동작이면 null.</summary>
    internal string? InsertedValueStepId { get; private set; }

    // spec5 7.3: 목록에서 고른 줄이 앵커(와 분기면 OK/NG 경로)가 된다. 기본은 고르지 않음 → 넣을 때 거절.
    public bool ShowConnectionList { get; }
    public string BranchPathHeading => T("Seq.Insert.BranchPath.Heading");
    public IReadOnlyList<BranchPathOption> BranchOptions { get; }
    public BranchPathOption? SelectedBranchOption
    {
        get => _selectedBranchOption;
        set
        {
            if (!SetProperty(ref _selectedBranchOption, value) || value is null) return;
            _anchor = _editor.Steps.FirstOrDefault(step => step.Id == value.StepId);
            _branchPath = value.Path;
        }
    }

    private IReadOnlyList<BranchPathOption> BuildBranchOptions()
    {
        if (!ShowConnectionList) return [];
        var options = new List<BranchPathOption>();
        foreach (var step in _editor.Steps.Where(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None)))
        {
            if (step.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange)
            {
                options.Add(new(string.Format(CultureInfo.CurrentCulture, T("Seq.Insert.BranchPath.Ok"), step.DisplayName), step.Id, SequenceInsertBranchPath.Ok));
                options.Add(new(string.Format(CultureInfo.CurrentCulture, T("Seq.Insert.BranchPath.Ng"), step.DisplayName), step.Id, SequenceInsertBranchPath.Ng));
            }
            else options.Add(new(string.Format(CultureInfo.CurrentCulture, T("Seq.Insert.BranchPath.After"), step.DisplayName), step.Id, SequenceInsertBranchPath.None));
        }
        return options;
    }
    public event EventHandler? Inserted;

    public StepInsertDevice? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!SetProperty(ref _selectedDevice, value)) return;
            ResetAxisTarget();
            foreach (var name in new[] { nameof(Actions), nameof(Notice), nameof(IsPusherSelected), nameof(PusherPathText),
                nameof(PusherGuideText), nameof(PusherWarningText), nameof(ShowAddBranch), nameof(HasAxisTarget) }) OnPropertyChanged(name);
        }
    }
    public bool HasAxisTarget => _selectedDevice?.AxisHomePosition is not null;
    public string AxisTargetText { get => _axisTargetText; set => SetProperty(ref _axisTargetText, value); }

    private void ResetAxisTarget() => AxisTargetText = _selectedDevice?.AxisHomePosition?.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty;

    public IReadOnlyList<StepInsertAction> Actions => _selectedDevice?.Actions ?? [];
    public string Notice => _selectedDevice?.Notice ?? string.Empty;

    // spec5:1470 R453: 푸셔 계열 장치를 고르면 판정 분기가 있을 때 "NG 경로 뒤"를 기본 위치로 알리고, 없으면 경고와 [분기 넣기]를 보인다.
    public bool IsPusherSelected => _selectedDevice?.IsPusher == true;
    public bool HasBranch => _editor.SelectedSequence?.Steps.Any(step => step.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange) == true;
    public string PusherPathText => IsPusherSelected && HasBranch ? T("Seq.Insert.Pusher.NgPath") : string.Empty;
    public string PusherGuideText => IsPusherSelected && HasBranch ? T("Seq.Insert.Pusher.Guide2") : string.Empty;
    public string PusherWarningText => IsPusherSelected && !HasBranch ? T("Seq.Insert.Pusher.NoBranch2") : string.Empty;
    public bool ShowAddBranch => PusherWarningText.Length > 0 && AddBranchCommand is not null;
    public string AddBranchLabel => T("RunCheck.Fix.AddBranch");
    public ICommand? AddBranchCommand { get; }
    public string ErrorText { get => _errorText; private set { if (SetProperty(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => _errorText.Length > 0;
    internal SequenceEditorViewModel Editor => _editor;
    public bool CanOfferCycleDraft => _editor.CanOfferCycleDraft;
    internal SequenceStepEditorItem? InsertionAnchor => _anchor;
    internal SequenceInsertBranchPath InsertionPath => _branchPath;

    private void RequestDraft(StepDraftKind kind)
    {
        if (ConfirmDraftAnchor()) DraftRequested?.Invoke(kind);
    }

    internal bool ConfirmDraftAnchor()
    {
        if (!ShowConnectionList || _anchor is not null) return true;
        ErrorText = T("Seq.Insert.AnchorRequired");
        return false;
    }

    // 실패하면 아무것도 넣지 않고 오류 문구를 팝업 안에 둔다(spec5:881).
    private void Insert(StepInsertAction action)
    {
        // 분기가 있는데 위치를 고르지 않으면 아무것도 넣지 않는다(spec5:877 · 7.3).
        if (ShowConnectionList && _anchor is null)
        {
            Succeeded = false;
            ErrorText = OpenVisionLanguageService.T("Seq.Insert.AnchorRequired", "삽입할 스텝을 먼저 선택하세요. 분기 경로를 임의로 정하지 않습니다.", "Select the step to insert after first. The branch path is not chosen for you.");
            return;
        }
        if (!_editor.IsEditable || _editor.IsStepTestBusy)
        {
            Succeeded = false;
            ErrorText = T("Shell.EditLockedToast");
            return;
        }

        Func<int, IReadOnlyList<SequenceStepDefinition>>? buildSteps = action.BuildSteps;
        if (action.PrepareSteps is { } prepare)
        {
            var result = prepare(AxisTargetText);
            if (result.Steps.Count == 0)
            {
                Succeeded = false;
                ErrorText = result.Error;
                return;
            }
            if (result.Steps.Any(step => step.Action == SequenceStepAction.WaitVisionResult))
            {
                if (_editor.SelectedSequence is not { } sequence)
                {
                    Succeeded = false;
                    ErrorText = T("Seq.Insert.AnchorRequired");
                    return;
                }

                string? anchorId = _anchor is { Action: not SequenceStepAction.Complete and not SequenceStepAction.None } live ? live.Id : null;
                if (!SequenceDraftInsertion.TryCreate(_editor.Project, sequence, anchorId, _branchPath,
                    result.Steps, out var plan, out var error, _editor.DraftRevision))
                {
                    Succeeded = false;
                    ErrorText = error;
                    return;
                }
                Succeeded = _editor.TryApplySequenceDraft(plan!, T("R24.AddStepTitle"), T("Seq.StepAddedLinked"));
                ErrorText = Succeeded ? string.Empty : _editor.StructuralEditStatus;
                if (Succeeded) Inserted?.Invoke(this, EventArgs.Empty);
                return;
            }

            buildSteps = first =>
            {
                var used = _editor.SelectedSequence!.Steps.Select(step => step.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var step in result.Steps)
                {
                    string id;
                    do { id = $"step-{first++}"; } while (!used.Add(id));
                    step.Id = id;
                }
                return result.Steps;
            };
        }

        var towerBranch = action.TowerRedOff is not null && _branchPath == SequenceInsertBranchPath.None
            ? _editor.Steps.FirstOrDefault(step => step.Action == SequenceStepAction.BranchInspection) : null;
        var anchor = _anchor;
        if (anchor is null && action.TowerRedOff is not null && !HasBranch)
            anchor = _editor.Steps.LastOrDefault(step => step.Action is not (SequenceStepAction.Complete or SequenceStepAction.None));
        Succeeded = towerBranch is not null
            ? _editor.InsertTowerRedAtVerdictBranch(towerBranch, action.Build!, action.TowerRedOff!)
            : buildSteps is not null ? _editor.InsertStepsAt(_anchor, buildSteps, _branchPath)
            : action.Build is { } build && _editor.InsertStepAt(anchor, build, _branchPath);
        ErrorText = Succeeded ? string.Empty : _editor.StructuralEditStatus;
        if (!Succeeded) return;
        if (action.TowerRedOff is not null && !HasBranch && _editor.SelectedSequence?.UnitId is { } unitId)
            _showTowerRedWithoutBranch?.Invoke(unitId);
        if (ReferenceEquals(action, DelayAction) || ReferenceEquals(action, LoopAction)) InsertedValueStepId = _editor.SelectedStep?.Id;
        Inserted?.Invoke(this, EventArgs.Empty);
    }

    // 우클릭한 장치의 시퀀스로 전환한다. 편집 취소로 전환을 거부했다면 창을 열지 않는다.
    internal static SequenceStepInsertPopupViewModel? ForDevice(MainViewModel main, Model.LayoutItem item, bool afterSelectedStep)
    {
        if (item.Component is not { } part || EquipmentOutlineViewModel.UnitSequenceOf(main, item) is not { } sequence) return null;
        var editor = main.SequenceEditor;
        var selectedBefore = ReferenceEquals(editor.SelectedSequence, sequence) ? editor.SelectedStep : null;
        editor.SelectSequence(sequence.Id);
        if (!ReferenceEquals(editor.SelectedSequence, sequence)) return null;
        var anchor = afterSelectedStep && selectedBefore is not null && editor.Steps.Contains(selectedBefore)
            ? selectedBefore : DefaultAnchorFor(editor, part.Id);
        return new SequenceStepInsertPopupViewModel(editor, anchor, main.AddJudgmentBranchCommand, part.Id, main.ShowTowerRedWithoutBranch);
    }

    // R6d 8: 장면 우클릭 [스텝 넣기]의 기본 위치 = 그 장치를 쓰는 마지막 스텝(분기 제외). 쓰는 스텝이 없으면 null(기존 기본 위치).
    internal static SequenceStepEditorItem? DefaultAnchorFor(SequenceEditorViewModel editor, string componentId)
    {
        if (editor.SelectedSequence is not { } sequence) return null;
        var targets = BuildDevices(editor.Project, sequence).FirstOrDefault(device => device.ComponentId == componentId)?.TargetIds;
        if (targets is null) return null;
        return editor.Steps.LastOrDefault(step => step.Action is not (SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange) && targets.Contains(step.TargetId));
    }

    // 복제 뒤 [지금 순서에 붙이기](LayoutAuthoringHistoryViewModel)도 같은 장치별 기본 스텝을 쓴다.
    internal static IReadOnlyList<StepInsertDevice> BuildDevices(MachineProjectDocument project, SequenceDefinition sequence)
    {
        var layout = project.Simulation.ActiveLayoutId is { Length: > 0 } activeId
            ? project.Layouts.FirstOrDefault(candidate => candidate.Id == activeId)
            : project.Layouts.Count == 1 ? project.Layouts[0] : null;
        var parts = layout?.Components.Where(part => string.Equals(part.UnitId ?? string.Empty, sequence.UnitId ?? string.Empty, StringComparison.Ordinal)).ToList() ?? [];
        var devices = new List<StepInsertDevice>();
        // 장면 우클릭 메뉴 "스텝 넣기"가 배치 장치 id로 이 창의 장치를 고를 수 있게 ComponentId를 붙인다.
        void AddFor(LayoutComponentDefinition part, StepInsertDevice device) => devices.Add(device with
        {
            ComponentId = part.Id,
            Name = ScreenNames.ExampleLabel(project, "Part", part.Id, device.Name)
        });
        string unitId = sequence.UnitId ?? string.Empty;

        // 명세 순서: 투입구 · 컨베이어 · 센서 · (축) · 카메라 · (실린더) · 배출구 · I/O
        foreach (var part in parts.Where(part => part.Kind == LayoutComponentKind.FeedPosition))
        {
            StepInsertAction[] actions = unitId.Length == 0 ? [] : [Act("Seq.Insert.Act.Feed", id => Step(id, "feed", part.Name, SequenceStepAction.FeedUnitWorkpiece, unitId, timeoutMs: 10000))];
            AddFor(part, new StepInsertDevice(T("Seq.Insert.Kind.Feed"), part.Name, actions, TargetIds: unitId.Length == 0 ? null : [unitId]));
        }
        foreach (var part in parts.Where(part => part.Kind == LayoutComponentKind.Conveyor))
        {
            string channelId = Device(project, part)?.Conveyor?.RunCommandChannelId ?? string.Empty;
            AddFor(part, channelId.Length == 0
                ? new StepInsertDevice(T("Seq.Insert.Kind.Conveyor"), part.Name, [], T("Seq.Insert.NoOutput"))
                : new StepInsertDevice(T("Seq.Insert.Kind.Conveyor"), part.Name,
                [
                    Act("Seq.Insert.Act.ConveyorOn", id => Step(id, "conveyor-run", part.Name, SequenceStepAction.SetSignal, channelId, "true")),
                    Act("Seq.Insert.Act.ConveyorOff", id => Step(id, "conveyor-stop", part.Name, SequenceStepAction.SetSignal, channelId, "false"))
                ], TargetIds: [channelId]));
        }
        foreach (var part in parts.Where(part => part.Kind == LayoutComponentKind.DigitalSensor))
        {
            string channelId = Device(project, part)?.Sensor?.OutputChannelId ?? string.Empty;
            AddFor(part, new StepInsertDevice(T("Seq.Insert.Kind.Sensor"), part.Name, channelId.Length == 0 ? [] :
            [
                Act("Seq.Insert.Act.DetectOn", id => Step(id, "detect", part.Name, SequenceStepAction.WaitSignal, channelId, "true", 5000)),
                Act("Seq.Insert.Act.DetectOff", id => Step(id, string.Format(CultureInfo.CurrentCulture, T("Seq.Insert.DetectOffName"), part.Name), part.Name, SequenceStepAction.WaitSignal, channelId, "false", 5000, named: true))
            ], TargetIds: channelId.Length == 0 ? null : [channelId]));
        }
        foreach (var part in parts.Where(part => part.Kind == LayoutComponentKind.LinearStage))
        {
            var axis = project.Axes.FirstOrDefault(candidate => candidate.Id == part.BehaviorBindingId);
            if (axis is null) continue;
            AddFor(part, new StepInsertDevice(T("Seq.Insert.Kind.Axis"), part.Name,
                [
                    AxisAction(project, part, axis, SequenceDraftAction.MoveWait, T("Seq.Draft.Action.MoveWait")),
                    AxisAction(project, part, axis, SequenceDraftAction.HomeWait,
                        string.Format(CultureInfo.CurrentCulture, T("Seq.Insert.HomeWait"), axis.HomePosition))
                ], TargetIds: [axis.Id], AxisHomePosition: axis.HomePosition));
        }
        foreach (var part in parts.Where(part => part.Kind == LayoutComponentKind.Camera && Device(project, part)?.Camera is not null))
        {
            string deviceId = part.BehaviorBindingId!;
            AddFor(part, new StepInsertDevice(T("Seq.Insert.Kind.Camera"), part.Name,
                [
                    Act("Seq.Insert.Act.Capture", id =>
                    {
                        var capture = SequenceDraftActions.Build(project, part, SequenceDraftAction.Capture)[0];
                        capture.Id = id;
                        return capture;
                    }),
                    Compound(T("Seq.Draft.Action.CaptureInspect"), _ =>
                    {
                        var sequence = SequenceDraftActions.Build(project, part, SequenceDraftAction.CaptureInspect);
                        if (sequence.Count == 0) return ([], T("Seq.Insert.InspectionRequired"));
                        return (sequence, string.Empty);
                    })
                ], TargetIds: [deviceId]));
        }
        foreach (var part in parts.Where(part => part.Kind == LayoutComponentKind.PneumaticCylinder))
        {
            var cylinder = Device(project, part)?.Cylinder;
            var actions = new List<StepInsertAction>();
            if (cylinder is not null && HasChannel(cylinder.ExtendCommandChannelId, ChannelKind.DigitalOutput))
            {
                if (HasChannel(cylinder.ExtendedSensorChannelId, ChannelKind.DigitalInput))
                    actions.Add(CylinderAction(project, part, SequenceDraftAction.ExtendWait, cylinder.ExtendDurationMilliseconds));
                if (HasChannel(cylinder.RetractedSensorChannelId, ChannelKind.DigitalInput))
                    actions.Add(CylinderAction(project, part, SequenceDraftAction.RetractWait, cylinder.RetractDurationMilliseconds));
            }
            // 진공 흡착은 푸셔가 아니다: 종류 이름을 "진공 척"으로 하고 NG 경로 안내(푸셔 전용)를 붙이지 않는다.
            bool vacuum = SequenceDraftActions.IsVacuum(part);
            AddFor(part, new StepInsertDevice(T(vacuum ? "Seq.Insert.Kind.Vacuum" : "Seq.Insert.Kind.Pusher"), part.Name, actions, IsPusher: !vacuum,
                TargetIds: cylinder is null ? null : [cylinder.ExtendCommandChannelId, cylinder.ExtendedSensorChannelId, cylinder.RetractedSensorChannelId]));
        }

        foreach (var part in parts.Where(part => part.Kind == LayoutComponentKind.ExitPosition))
        {
            string route = string.IsNullOrEmpty(part.MaterialRoute) || part.MaterialRoute == "COMMON" ? "auto" : part.MaterialRoute;
            AddFor(part, new StepInsertDevice(T("Seq.Insert.Kind.Exit"), part.Name,
                [Act("Seq.Insert.Act.Eject", id => Step(id, "eject", part.Name, SequenceStepAction.EjectUnitWorkpiece, part.Id, route))], TargetIds: [part.Id]));
        }
        foreach (var part in parts.Where(part => part.Kind == LayoutComponentKind.DigitalIo))
        {
            var device = Device(project, part);
            if (part.Preset == "tower" && device is { Kind: DeviceKind.IoBlock, ChannelIds: [var red, ..] towerChannels }
                && project.Channels.Any(channel => channel.Id == red && channel.Kind == ChannelKind.DigitalOutput))
            {
                // 적색 ON은 판정 분기 NG 경로 맨 앞에 넣는다(R5Z62). 역할 검증 2회차: 이름을 "녹색 경광등(OK)"으로 지어도 단추가 "적색 ON" 하나뿐이었다.
                // 타워램프 프리셋의 출력 순서(적 · 황 · 녹)대로 장치에 있는 색 출력마다 ON 단추를 보인다. 황 · 녹은 고른 연결에 그대로 넣는다.
                var towerActions = new List<StepInsertAction>
                {
                    new(UnitSequenceGenerationWorkflow.StepName("lamp-red-on", part.Name),
                        id => Step(id, "lamp-red-on", part.Name, SequenceStepAction.SetSignal, red, "true"),
                        TowerRedOff: id => Step(id, "lamp-red-off", part.Name, SequenceStepAction.SetSignal, red, "false"))
                };
                string[] colorRoles = ["lamp-yellow-on", "lamp-green-on"];
                for (int index = 1; index < Math.Min(towerChannels.Count, colorRoles.Length + 1); index++)
                {
                    var channelId = towerChannels[index];
                    var role = colorRoles[index - 1];
                    if (project.Channels.Any(channel => channel.Id == channelId && channel.Kind == ChannelKind.DigitalOutput))
                        towerActions.Add(new(UnitSequenceGenerationWorkflow.StepName(role, part.Name),
                            id => Step(id, role, part.Name, SequenceStepAction.SetSignal, channelId, "true")));
                }
                AddFor(part, new StepInsertDevice(T("Seq.Insert.Kind.Io"), part.Name, towerActions,
                    TargetIds: [.. towerChannels]));
                continue;
            }
            var outputs = (device?.ChannelIds ?? []).Where(channelId => project.Channels.Any(channel => channel.Id == channelId && channel.Kind == ChannelKind.DigitalOutput)).ToList();
            AddFor(part, outputs.Count != 1
                ? new StepInsertDevice(T("Seq.Insert.Kind.Io"), part.Name, [], T("Seq.Insert.NoOutput"))
                : new StepInsertDevice(T("Seq.Insert.Kind.Io"), part.Name,
                [
                    Act("Seq.Insert.Act.IoOn", id => Step(id, "light-on", part.Name, SequenceStepAction.SetSignal, outputs[0], "true")),
                    Act("Seq.Insert.Act.IoOff", id => Step(id, "light-off", part.Name, SequenceStepAction.SetSignal, outputs[0], "false"))
                ], TargetIds: [outputs[0]]));
        }
        // R5Z41: 로봇 — 점별 이동 + 도착 대기, 그리퍼 닫기(진공 ON) + 확인 대기, 그리퍼 열기(진공 OFF). 대상은 항상 그 로봇의 신호다.
        foreach (var part in parts.Where(part => part.Kind == LayoutComponentKind.Robot && Device(project, part)?.Robot is not null))
        {
            var robot = Device(project, part)!.Robot!;
            var actions = new List<StepInsertAction>();
            foreach (var point in robot.Points)
                AddRobotAction(actions, string.Format(CultureInfo.CurrentCulture, T("Seq.Insert.Robot.Move"), part.Name, point.Name), RobotStepKind.MoveAndWait, part.Name, robot, point);
            AddRobotAction(actions, T(robot.IsVacuum ? "Seq.Insert.Robot.VacuumOn" : "Seq.Insert.Robot.Grip"), RobotStepKind.GripAndConfirm, part.Name, robot, null);
            AddRobotAction(actions, T(robot.IsVacuum ? "Seq.Insert.Robot.VacuumOff" : "Seq.Insert.Robot.Release"), RobotStepKind.Release, part.Name, robot, null);
            AddFor(part, new StepInsertDevice(T("Seq.Insert.Kind.Robot"), part.Name, actions, actions.Count == 0 ? T("Seq.Insert.NoOutput") : string.Empty,
                TargetIds: robot.Points.Select(point => point.MoveCommandChannelId).Concat([robot.InPositionChannelId, robot.GripCommandChannelId, robot.GrippedChannelId]).Where(id => id.Length > 0).Distinct().ToList()));
        }
        return devices;

        bool HasChannel(string id, ChannelKind kind) => project.Channels.Any(channel => channel.Id == id && channel.Kind == kind);
    }

    // 채널이 비어 스텝을 만들 수 없는 동작은 넣지 않는다.
    private static StepInsertAction Compound(string label, Func<string, (IReadOnlyList<SequenceStepDefinition>, string)> prepare) =>
        new(label, null) { PrepareSteps = prepare };

    private static StepInsertAction AxisAction(MachineProjectDocument project, LayoutComponentDefinition part,
        OpenVisionLab.Machine.Core.Axes.VirtualAxisDefinition axis, SequenceDraftAction action, string label) => Compound(label, text =>
    {
        double minimum = axis.SoftLimitMin ?? 0;
        double maximum = axis.SoftLimitMax ?? 300;
        double goal = axis.HomePosition;
        if ((action == SequenceDraftAction.MoveWait && !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out goal))
            || !double.IsFinite(goal) || goal < minimum || goal > maximum)
            return ([], string.Format(CultureInfo.CurrentCulture, T("Seq.Insert.AxisTargetRange"), minimum, maximum));

        double distance = Math.Max(Math.Abs(goal - minimum), Math.Abs(goal - maximum));
        int? timeout = axis.MaxVelocity > 0 ? CompletionTimeout(distance / axis.MaxVelocity) : null;
        return timeout is { } ms ? (SequenceDraftActions.Build(project, part, action, goal, ms), string.Empty)
            : ([], T("Seq.Insert.AxisWaitTooLong"));
    });

    private static StepInsertAction CylinderAction(MachineProjectDocument project, LayoutComponentDefinition part,
        SequenceDraftAction action, int motionMilliseconds) => Compound(SequenceDraftActions.CylinderCaption(part, action), _ =>
    {
        int? timeout = CompletionTimeout(motionMilliseconds / 1000d);
        return timeout is { } ms ? (SequenceDraftActions.Build(project, part, action, waitMilliseconds: ms), string.Empty)
            : ([], T("Seq.Insert.CylinderWaitTooLong"));
    });

    private static int? CompletionTimeout(double motionSeconds)
    {
        double seconds = Math.Max(5, Math.Ceiling(motionSeconds + 1));
        return double.IsFinite(seconds) && seconds <= 120 ? (int)seconds * 1000 : null;
    }

    private static void AddRobotAction(List<StepInsertAction> actions, string label, RobotStepKind kind, string robotName, RobotDefinition robot, RobotPointDefinition? point)
    {
        IReadOnlyList<SequenceStepDefinition> Steps(int ordinal) => SequenceStepTemplateCatalog.CreateRobotSteps(kind, robotName, robot, point, ordinal, UnitSequenceGenerationWorkflow.StepName);
        if (Steps(1).Count == 0) return;
        actions.Add(new StepInsertAction(label, id => { var first = Steps(1)[0]; first.Id = id; return first; }, Steps));
    }

    private static DeviceDefinition? Device(MachineProjectDocument project, LayoutComponentDefinition part) =>
        project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId);

    private static StepInsertAction Act(string labelKey, Func<string, SequenceStepDefinition> build) => new(T(labelKey), build);

    // 이름은 생성기와 같은 역할 문구(UnitSequenceGenerationWorkflow.StepName)를 쓴다. named: role이 이미 완성된 이름.
    private static SequenceStepDefinition Step(string id, string role, string targetName, SequenceStepAction action, string target, string parameter = "", int timeoutMs = 0, bool named = false) => new()
    {
        Id = id,
        Name = named ? role : UnitSequenceGenerationWorkflow.StepName(role, targetName),
        Action = action,
        TargetId = target,
        Parameter = parameter,
        TimeoutMs = timeoutMs
    };

    private static string T(string key) => OpenVisionLanguageService.T(key);
}
