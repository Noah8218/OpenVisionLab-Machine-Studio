using System.Collections.Specialized;
using System.ComponentModel;
using OpenVisionLab.Localization;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>3단계 도크 칩 한 개. Kind는 왼쪽 테두리 색 구분(vision · branch)이다.</summary>
public sealed record VisionDockChip(SequenceStepEditorItem Step, string NumberText, string Kind, bool IsSelected, string ToolTipText)
{
    // 시안 r44StepIcon: 촬영 · 검사 · 분기(SequenceTaskGroupViewModel.KindIconKey와 같은 키).
    public string IconKey => Step.Action switch { SequenceStepAction.TriggerCamera => "r44.camera", SequenceStepAction.WaitVisionResult => "r44.inspect", _ => "r44.branch" };

    /// <summary>
    /// 시안 r44Step title "번호. 이름 · 대상 (꼬리표) · 다음". 다음은 시안 nextText처럼 다음 스텝 "번호. 이름",
    /// 판정 분기는 OK · NG 갈래, 신호 분기는 참 · 거짓 갈래, 끝 스텝은 "사이클 종료", 다음을 정하지 않았으면 "다음"이다.
    /// </summary>
    internal static string BuildToolTip(SequenceStepEditorItem step, IReadOnlyList<SequenceStepEditorItem> steps)
    {
        string Label(string? id) => string.IsNullOrWhiteSpace(id) ? OpenVisionLanguageService.Tr("미지정")
            : steps.FirstOrDefault(other => other.Id == id) is { } next ? $"{next.Order}. {next.DisplayName}" : OpenVisionLanguageService.Tr("(없는 스텝)");
        var tag = step.AvailableTargets.FirstOrDefault(target => string.Equals(target.Id, step.TargetId, StringComparison.Ordinal))?.DisplayTag;
        var target = string.IsNullOrEmpty(tag) ? step.TargetDisplayName : $"{step.TargetDisplayName} ({tag})";
        var after = step.IsTerminal ? OpenVisionLanguageService.T("R24.CycleEnd")
            : step.Action == SequenceStepAction.BranchInspection ? $"OK → {Label(step.NextStepId)} NG → {Label(step.FailureStepId)}"
            : step.Action == SequenceStepAction.IfSignal ? $"{OpenVisionLanguageService.Tr("참")} → {Label(step.NextStepId)} {OpenVisionLanguageService.Tr("거짓")} → {Label(step.FailureStepId)}"
            : string.IsNullOrWhiteSpace(step.NextStepId) ? OpenVisionLanguageService.T("Sequence.Next") : Label(step.NextStepId);
        return $"{step.Order}. {step.DisplayName} · {target} · {after}";
    }
}

/// <summary>시안 r44VisionDock: 현재 카메라의 촬영·검사 스텝과 현재 유닛의 분기 스텝만 모은 도크 맥락 줄 자료.
/// 현재 유닛 = SequenceEditor.SelectedSequence(Steps), 현재 카메라 = Camera.SelectedCameraId. 두 곳이 바뀔 때마다 다시 만든다.</summary>
public sealed class VisionDockContextViewModel : ViewModelBase
{
    private readonly CameraCommissioningViewModel _camera;
    private readonly SequenceEditorViewModel _editor;
    private IReadOnlyList<VisionDockChip> _chips = [];
    private string _contextText = string.Empty;
    private bool _isFullLane;

    public VisionDockContextViewModel(CameraCommissioningViewModel camera, SequenceEditorViewModel editor)
    {
        _camera = camera;
        _editor = editor;
        ToggleFullLaneCommand = new RelayCommand(_ => IsFullLane = !IsFullLane);
        camera.PropertyChanged += OnSourceChanged;
        editor.PropertyChanged += OnSourceChanged;
        editor.Steps.CollectionChanged += OnStepsChanged;
        Refresh();
    }

    public IReadOnlyList<VisionDockChip> Chips { get => _chips; private set => SetProperty(ref _chips, value); }

    /// <summary>'&lt;카메라 이름&gt; · &lt;관련 수&gt;/&lt;전체 스텝 수&gt; 스텝'.</summary>
    public string ContextText { get => _contextText; private set => SetProperty(ref _contextText, value); }

    /// <summary>시안 R44.visionFull: 켜면 3단계 도크가 칩 대신 전체 스텝 레인을 보인다. 세션 값(저장 안 함).</summary>
    public bool IsFullLane { get => _isFullLane; private set => SetProperty(ref _isFullLane, value); }

    public RelayCommand ToggleFullLaneCommand { get; }

    private void OnSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CameraCommissioningViewModel.SelectedCameraId) or nameof(SequenceEditorViewModel.SelectedSequence) or nameof(SequenceEditorViewModel.SelectedStep)) Refresh();
    }

    private void OnStepsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        var cameraId = _camera.SelectedCameraId;
        var steps = _editor.Steps;
        var selectedId = _editor.SelectedStep?.Id;
        var chips = new List<VisionDockChip>();
        foreach (var step in steps)
        {
            var kind = step.Action switch
            {
                SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal => "branch",
                SequenceStepAction.TriggerCamera or SequenceStepAction.WaitVisionResult when cameraId is not null && step.TargetId == cameraId => "vision",
                _ => null
            };
            if (kind is not null) chips.Add(new VisionDockChip(step, step.Order.ToString("00"), kind, step.Id == selectedId, VisionDockChip.BuildToolTip(step, steps)));
        }
        // 실행 중에는 카메라 선택 알림이 스냅샷마다 와서 이 갱신이 불린다. 칩이 그대로면 목록을 바꾸지 않아 칩 줄이 항목을 다시 만들지 않게 한다.
        if (!chips.SequenceEqual(_chips)) Chips = chips;
        ContextText = $"{_camera.SelectedVirtualCamera?.Name} · {chips.Count}/{steps.Count} 스텝";
    }
}
