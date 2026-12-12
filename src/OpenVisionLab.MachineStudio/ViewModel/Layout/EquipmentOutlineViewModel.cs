using System.ComponentModel;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>장치 목록이 연결된 동안 장면 선택과 카메라 초안을 맞춘다.</summary>
internal sealed class EquipmentOutlineViewModel
{
    private MainViewModel? _main;

    internal EquipmentOutlineViewModel(Action<StepInsertPositionViewModel> showPosition)
    {
        InsertStepCommand = new RelayCommand(_ =>
        {
            if (_main is not { IsSceneEditable: true } main || main.Layout.SelectedItem is not { Component: { } part } item
                || UnitSequenceOf(main, item) is not { } sequence) return;
            var editor = main.SequenceEditor;
            var selectedStepId = ReferenceEquals(editor.SelectedSequence, sequence) ? editor.SelectedStep?.Id : null;
            editor.SelectSequence(sequence.Id);
            if (ReferenceEquals(editor.SelectedSequence, sequence))
                showPosition(new StepInsertPositionViewModel(editor, editor.Project, part, selectedStepId));
        });
    }

    internal ICommand InsertStepCommand { get; }

    internal void Connect(MainViewModel? main)
    {
        if (_main is not null)
        {
            _main.Layout.PropertyChanged -= OnSelectionChanged;
            _main.Camera.PropertyChanged -= OnCameraChanged;
        }
        _main = main;
        if (main is null) return;
        main.Layout.PropertyChanged += OnSelectionChanged;
        main.Camera.PropertyChanged += OnCameraChanged;
        SyncSelectedCamera();
    }

    private void OnSelectionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MachineLayoutViewModel.SelectedItems)) SyncSelectedCamera();
    }

    private void SyncSelectedCamera()
    {
        if (_main is not { } main || main.Layout.SelectionCount != 1 ||
            main.Layout.SelectedItem is not { Component.Kind: LayoutComponentKind.Camera } item) return;
        if (main.Camera.SelectedCameraId != item.BehaviorBindingId) main.Camera.SelectedCameraId = item.BehaviorBindingId;
    }

    private void OnCameraChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CameraCommissioningViewModel.SelectedCameraId)
            or nameof(CameraCommissioningViewModel.IsCaptureSpot1) or nameof(CameraCommissioningViewModel.IsCaptureSpot2)
            or nameof(CameraCommissioningViewModel.IsCaptureSpot4) or nameof(CameraCommissioningViewModel.IsCaptureSpot9))
            _main?.Layout.SelectedComponentEditor?.NotifyCameraCaptureChanged();
    }

    internal static SequenceDefinition? UnitSequenceOf(MainViewModel main, LayoutItem item) =>
        item.Component is { } part ? main.SequenceEditor.Sequences.FirstOrDefault(sequence => (sequence.UnitId ?? string.Empty) == (part.UnitId ?? string.Empty)) : null;
}

/// <summary>메뉴가 열릴 때의 선택과 편집 상태를 기준으로 표시할 문구와 실행 가능 여부를 읽는다.</summary>
internal sealed class EquipmentDeviceMenu(MainViewModel main, LayoutItem item)
{
    public string? RepickUnitId => item.Component?.Kind == LayoutComponentKind.RotaryStage ? item.Component.UnitId : null;
    public string? RepickDisabledReason => RepickUnitId is { } unitId ? main.TableNgRepickDisabledReason(unitId) : null;
    public ICommand RepickCommand { get; } = new RelayCommand(parameter =>
    {
        if (parameter is string unitId) main.TryRepickTableNg(unitId);
    }, parameter => parameter is string unitId && main.TableNgRepickDisabledReason(unitId) is null);

    public string RenameText => main.DeviceRenameMenuText(item);
    public string SelectUnitText => main.DeviceSelectUnitMenuText(item);
    public bool CanGroup => main.Layout.CanGroupMenu;
    public bool CanUngroup => main.Layout.CanUngroupMenu;
    public bool CanRenameGroup => main.Layout.CanRenameGroupMenu && main.IsSceneEditable;
    public bool CanInsertStep => main.IsSceneEditable && EquipmentOutlineViewModel.UnitSequenceOf(main, item) is not null;
    public string? InsertStepHint => main.IsSceneEditable ? null : OpenVisionLanguageService.T("Shell.EditLockedToast");
}
