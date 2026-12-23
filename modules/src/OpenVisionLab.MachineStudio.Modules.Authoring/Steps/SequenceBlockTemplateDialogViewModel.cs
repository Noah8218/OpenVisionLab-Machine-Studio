using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Sequence.Authoring;

namespace OpenVisionLab.MachineStudio.ViewModel;

public enum BlockTemplateKind { CaptureInspect, CaptureInspectBranch, ConveyorStop, CylinderCycle }

/// <summary>"템플릿" 선택 상자의 한 줄.</summary>
public sealed record BlockTemplateOption(BlockTemplateKind Kind, string Name);

/// <summary>장치 선택 상자의 한 줄("〈ID〉 · 〈이름〉").</summary>
public sealed record BlockTemplateDevice(string Display, LayoutComponentDefinition Part);

/// <summary>"삽입 위치" 선택 상자의 한 줄. Anchor가 null이면 스텝이 없어 "처음"이다.</summary>
public sealed record BlockTemplatePosition(string Label, SequenceStepEditorItem? Anchor, SequenceInsertBranchPath Path = SequenceInsertBranchPath.None);

/// <summary>
/// 역할: 메뉴 "스텝 묶음 넣기(블록 템플릿)…" 창(시안 83, spec5 "블록 템플릿 삽입")의 입력과 삽입.
/// 흐름: 템플릿을 고르면 그 템플릿이 쓰는 장치 선택만 보인다(현재 유닛의 해당 종류 장치). [삽입]은 SequenceEditorViewModel.InsertStepsAt로 편집 1건을 만든다.
/// 상태: 판정 분기 템플릿은 OK/NG 연결 생성이 필요해 아직 넣지 않는다(준비 중 문구).
/// 연관 클래스: SequenceEditorViewModel(삽입 · 거절 사유), SequenceBlockTemplateDialog(창).
/// </summary>
public sealed class SequenceBlockTemplateDialogViewModel : ViewModelBase
{
    private const int StepTimeoutMs = 5000;
    private const int InspectionTimeoutMs = 15000;

    private readonly SequenceEditorViewModel _editor;

    private BlockTemplateOption? _selectedTemplate;
    private BlockTemplateDevice? _selectedPrimary;
    private BlockTemplateDevice? _selectedSecondary;
    private BlockTemplatePosition? _selectedPosition;
    private IReadOnlyList<BlockTemplateDevice> _primaryDevices = [];
    private IReadOnlyList<BlockTemplateDevice> _secondaryDevices = [];
    private string _primaryLabel = string.Empty;
    private string _secondaryLabel = string.Empty;
    private string _errorText = string.Empty;

    public SequenceBlockTemplateDialogViewModel(SequenceEditorViewModel editor, SequenceStepEditorItem? entryAnchor = null,
        SequenceInsertBranchPath entryPath = SequenceInsertBranchPath.None)
    {
        _editor = editor;
        InsertCommand = new RelayCommand(_ =>
        {
            if (TryInsert()) CloseRequested?.Invoke();
        });

        Templates =
        [
            new(BlockTemplateKind.CaptureInspect, Tr("촬영·검사")),
            new(BlockTemplateKind.CaptureInspectBranch, Tr("촬영·검사·판정 분기")),
            new(BlockTemplateKind.ConveyorStop, Tr("이송·정지")),
            new(BlockTemplateKind.CylinderCycle, Tr("실린더 왕복")),
        ];
        Positions = BuildPositions(editor.Steps);
        _selectedPosition = entryAnchor is null
            ? DefaultPosition(Positions, editor)
            : Positions.FirstOrDefault(position => ReferenceEquals(position.Anchor, entryAnchor) && position.Path == entryPath);
        SelectedTemplate = Templates[0];
    }

    public string TemplateLabel => Tr("템플릿");
    public ICommand InsertCommand { get; }
    internal event Action? CloseRequested;
    public string PositionLabel => Tr("삽입 위치 (선택한 스텝 뒤)");
    public IReadOnlyList<BlockTemplateOption> Templates { get; }
    public IReadOnlyList<BlockTemplatePosition> Positions { get; }

    public BlockTemplateOption? SelectedTemplate
    {
        get => _selectedTemplate;
        set { if (SetProperty(ref _selectedTemplate, value)) RefreshDevices(); }
    }

    public string PrimaryLabel { get => _primaryLabel; private set => SetProperty(ref _primaryLabel, value); }
    public IReadOnlyList<BlockTemplateDevice> PrimaryDevices { get => _primaryDevices; private set => SetProperty(ref _primaryDevices, value); }
    public BlockTemplateDevice? SelectedPrimary { get => _selectedPrimary; set => SetProperty(ref _selectedPrimary, value); }

    public string SecondaryLabel { get => _secondaryLabel; private set { if (SetProperty(ref _secondaryLabel, value)) OnPropertyChanged(nameof(HasSecondary)); } }
    public IReadOnlyList<BlockTemplateDevice> SecondaryDevices { get => _secondaryDevices; private set => SetProperty(ref _secondaryDevices, value); }
    public BlockTemplateDevice? SelectedSecondary { get => _selectedSecondary; set => SetProperty(ref _selectedSecondary, value); }
    public bool HasSecondary => _secondaryLabel.Length > 0;

    public BlockTemplatePosition? SelectedPosition { get => _selectedPosition; set => SetProperty(ref _selectedPosition, value); }

    public string ErrorText { get => _errorText; private set { if (SetProperty(ref _errorText, value)) OnPropertyChanged(nameof(HasError)); } }
    public bool HasError => _errorText.Length > 0;

    // 템플릿마다 쓰는 장치가 다르다(spec5): 카메라 / 컨베이어 + 센서 / 실린더. 쓰지 않는 장치 선택은 숨긴다.
    private void RefreshDevices()
    {
        ErrorText = string.Empty;
        var kind = _selectedTemplate?.Kind;
        var primaryLabel = string.Empty;
        var primary = new List<BlockTemplateDevice>();
        switch (kind)
        {
            case BlockTemplateKind.CaptureInspect or BlockTemplateKind.CaptureInspectBranch:
                primaryLabel = Tr("2D 카메라/3D 프로파일 센서");
                primary = Devices(LayoutComponentKind.Camera, part => Device(part)?.Camera is not null);
                break;
            case BlockTemplateKind.ConveyorStop:
                primaryLabel = Tr("컨베이어");
                primary = Devices(LayoutComponentKind.Conveyor, part => !string.IsNullOrEmpty(Device(part)?.Conveyor?.RunCommandChannelId));
                break;
            case BlockTemplateKind.CylinderCycle:
                primaryLabel = Tr("실린더");
                primary = Devices(LayoutComponentKind.PneumaticCylinder, part => Device(part)?.Cylinder is not null);
                break;
        }
        PrimaryLabel = primaryLabel;
        PrimaryDevices = primary;
        var hasSensor = kind == BlockTemplateKind.ConveyorStop;
        SecondaryLabel = hasSensor ? Tr("센서") : string.Empty;
        SecondaryDevices = hasSensor ? Devices(LayoutComponentKind.DigitalSensor, part => !string.IsNullOrEmpty(Device(part)?.Sensor?.OutputChannelId)) : [];
        SelectedPrimary = PrimaryDevices.FirstOrDefault();
        SelectedSecondary = SecondaryDevices.FirstOrDefault();
    }

    /// <summary>[삽입]. 성공하면 true(창을 닫는다). 실패하면 아무것도 넣지 않고 사유를 ErrorText에 둔다.</summary>
    public bool TryInsert()
    {
        ErrorText = string.Empty;
        if (_editor.SelectedSequence is not { } sequence) return Fail(Tr("먼저 유닛을 선택하세요."));
        if (_selectedTemplate is not { } template) return false;
        if (_selectedPrimary is null) return Fail(NoDevice(PrimaryLabel));
        if (HasSecondary && _selectedSecondary is null) return Fail(NoDevice(SecondaryLabel));

        var primary = _selectedPrimary.Part;
        var secondary = _selectedSecondary?.Part;
        var steps = template.Kind switch
        {
            BlockTemplateKind.CaptureInspect or BlockTemplateKind.CaptureInspectBranch => CaptureInspect(primary),
            BlockTemplateKind.ConveyorStop => ConveyorStop(primary, secondary!),
            BlockTemplateKind.CylinderCycle => CylinderCycle(primary),
            _ => [],
        };
        if (template.Kind == BlockTemplateKind.CaptureInspectBranch)
        {
            if (sequence.UnitId is not { Length: > 0 } unitId) return Fail(Tr("먼저 유닛을 선택하세요."));
            steps.Add(Step("branch", primary.Name, SequenceStepAction.BranchInspection, unitId));
        }
        if (_selectedPosition is not { } position) return Fail(OpenVisionLanguageService.T("Seq.Insert.BranchPathRequired"));
        if (!SequenceDraftInsertion.TryCreate(_editor.Project, sequence, position.Anchor?.Id, position.Path, steps, out var plan, out var error, _editor.DraftRevision))
            return Fail(error);
        var editName = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.Block.EditName"), template.Name);
        var success = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.Block.Inserted"), steps.Count);
        if (_editor.TryApplySequenceDraft(plan!, editName, success)) return true;
        return Fail(_editor.StructuralEditStatus.Length > 0 ? _editor.StructuralEditStatus : Tr("스텝을 넣을 수 없습니다."));
    }

    private bool Fail(string message)
    {
        ErrorText = message;
        return false;
    }

    private static string NoDevice(string kindLabel) =>
        string.Format(CultureInfo.CurrentCulture, Tr("이 유닛에 {0}가 없습니다. 1단계에서 먼저 추가하세요."), kindLabel);

    private List<SequenceStepDefinition> CaptureInspect(LayoutComponentDefinition part)
    {
        var camera = Device(part)!;
        return
        [
            Step("capture", part.Name, SequenceStepAction.TriggerCamera, camera.Id, camera.Camera!.NumericalInput?.RecipeName ?? "default"),
            Step("result", part.Name, SequenceStepAction.WaitVisionResult, camera.Id, timeoutMs: InspectionTimeoutMs),
        ];
    }

    private List<SequenceStepDefinition> ConveyorStop(LayoutComponentDefinition conveyor, LayoutComponentDefinition sensor)
    {
        var runChannel = Device(conveyor)!.Conveyor!.RunCommandChannelId;
        var sensorChannel = Device(sensor)!.Sensor!.OutputChannelId;
        return
        [
            Step("conveyor-run", conveyor.Name, SequenceStepAction.SetSignal, runChannel, "true"),
            Step("detect", sensor.Name, SequenceStepAction.WaitSignal, sensorChannel, "true", StepTimeoutMs),
            Step("conveyor-stop", conveyor.Name, SequenceStepAction.SetSignal, runChannel, "false"),
        ];
    }

    // UnitSequenceGenerator.AddExtend/AddRetract와 같은 스텝 구성이다(생성기 안쪽 메서드라 직접 부를 수 없다).
    private List<SequenceStepDefinition> CylinderCycle(LayoutComponentDefinition part)
    {
        var cylinder = Device(part)!.Cylinder!;
        return
        [
            Step(SequenceDraftActions.CylinderRole(part, "extend"), part.Name, SequenceStepAction.SetSignal, cylinder.ExtendCommandChannelId, "true"),
            Step(SequenceDraftActions.CylinderRole(part, "extended"), part.Name, SequenceStepAction.WaitSignal, cylinder.ExtendedSensorChannelId, "true", StepTimeoutMs),
            Step(SequenceDraftActions.CylinderRole(part, "retract"), part.Name, SequenceStepAction.SetSignal, cylinder.ExtendCommandChannelId, "false"),
            Step(SequenceDraftActions.CylinderRole(part, "retracted"), part.Name, SequenceStepAction.WaitSignal, cylinder.RetractedSensorChannelId, "true", StepTimeoutMs),
        ];
    }

    private static SequenceStepDefinition Step(string role, string targetName, SequenceStepAction action, string target, string parameter = "", int timeoutMs = 0) => new()
    {
        Name = UnitSequenceGenerationWorkflow.StepName(role, targetName),
        Action = action,
        TargetId = target,
        Parameter = parameter,
        TimeoutMs = timeoutMs,
    };

    private DeviceDefinition? Device(LayoutComponentDefinition part) =>
        _editor.Project.Devices.FirstOrDefault(device => device.Id == part.BehaviorBindingId);

    // 현재 유닛의 장치만: BuildDevices와 같은 규칙(활성 배치, 없으면 배치가 하나일 때 그것)으로 배치를 찾는다.
    private List<BlockTemplateDevice> Devices(LayoutComponentKind kind, Func<LayoutComponentDefinition, bool> usable)
    {
        if (_editor.SelectedSequence is not { } sequence) return [];
        var project = _editor.Project;
        var layout = project.Simulation.ActiveLayoutId is { Length: > 0 } activeId
            ? project.Layouts.FirstOrDefault(candidate => candidate.Id == activeId)
            : project.Layouts.Count == 1 ? project.Layouts[0] : null;
        var labels = ScreenNames.LayoutPartLabels(project);
        return (layout?.Components ?? [])
            .Where(part => part.Kind == kind && string.Equals(part.UnitId ?? string.Empty, sequence.UnitId ?? string.Empty, StringComparison.Ordinal) && usable(part))
            .Select(part => new BlockTemplateDevice(labels.GetValueOrDefault(part.Id, part.Name), part))
            .ToList();
    }

    // spec5 "삽입 위치": "#NN 이름". 종료 스텝은 제외하고, 스텝이 없으면 "처음" 한 줄.
    private static IReadOnlyList<BlockTemplatePosition> BuildPositions(IReadOnlyList<SequenceStepEditorItem> steps)
    {
        var positions = new List<BlockTemplatePosition>();
        for (var index = 0; index < steps.Count; index++)
        {
            var step = steps[index];
            if (IsTerminal(step)) continue;
            string number = (index + 1).ToString("00", CultureInfo.InvariantCulture);
            if (step.Action is SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange)
            {
                positions.Add(new(BranchPositionLabel("StepInsertPos.OkPath", number, step.DisplayName), step, SequenceInsertBranchPath.Ok));
                positions.Add(new(BranchPositionLabel("StepInsertPos.NgPath", number, step.DisplayName), step, SequenceInsertBranchPath.Ng));
            }
            else positions.Add(new($"#{number} {step.DisplayName}", step));
        }
        if (positions.Count == 0) positions.Add(new(Tr("처음"), null));
        return positions;
    }

    // 선택한 스텝이 기본이고, 없거나 종료 스텝이면 마지막 스텝이다.
    private static BlockTemplatePosition? DefaultPosition(IReadOnlyList<BlockTemplatePosition> positions, SequenceEditorViewModel editor)
    {
        var anchor = editor.SelectedStep is { } selected && !IsTerminal(selected) ? selected : positions[^1].Anchor;
        return positions.FirstOrDefault(position => ReferenceEquals(position.Anchor, anchor) && position.Path == SequenceInsertBranchPath.None);
    }

    private static string BranchPositionLabel(string key, string number, string name) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), number, name);

    private static bool IsTerminal(SequenceStepEditorItem step) => step.Action is SequenceStepAction.Complete or SequenceStepAction.None;

    private static string Tr(string korean) => OpenVisionLanguageService.Tr(korean);
}
