using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OpenVisionLab.MachineStudio.View.Project;

/// <summary>
/// 시안 v24 V04: 3. 비전 설정 카메라 속성 칸의 묶음 접힘 상태(촬영 → 판정 → 장치 · 위치 · 시야 · 출력).
/// 비전 설정은 이미지에 집중하므로 촬영 · 판정만 펼친 채 시작하고 뒤 넷은 접는다.
/// 칸(<see cref="InspectionCameraPropertiesView"/>)은 단계를 오갈 때 다시 만들어질 수 있어 상태를 앱 실행 동안 여기 둔다.
/// 1. 장비 배치 속성 열의 묶음 접힘과는 따로다(저장하지 않음).
/// </summary>
public sealed class InspectionCameraGroupState : INotifyPropertyChanged
{
    private bool _isCaptureExpanded = true;
    private bool _isJudgeExpanded = true;
    private bool _isDeviceExpanded;
    private bool _isPositionExpanded;
    private bool _isViewExpanded;
    private bool _isOutputExpanded;

    public static InspectionCameraGroupState Current { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsCaptureExpanded { get => _isCaptureExpanded; set => Set(ref _isCaptureExpanded, value); }

    public bool IsJudgeExpanded { get => _isJudgeExpanded; set => Set(ref _isJudgeExpanded, value); }

    public bool IsDeviceExpanded { get => _isDeviceExpanded; set => Set(ref _isDeviceExpanded, value); }

    public bool IsPositionExpanded { get => _isPositionExpanded; set => Set(ref _isPositionExpanded, value); }

    public bool IsViewExpanded { get => _isViewExpanded; set => Set(ref _isViewExpanded, value); }

    public bool IsOutputExpanded { get => _isOutputExpanded; set => Set(ref _isOutputExpanded, value); }

    /// <summary>시험 · 레시피 다시 열기에서 처음 모양으로 되돌린다.</summary>
    public void Reset()
    {
        IsCaptureExpanded = true;
        IsJudgeExpanded = true;
        IsDeviceExpanded = false;
        IsPositionExpanded = false;
        IsViewExpanded = false;
        IsOutputExpanded = false;
    }

    private void Set(ref bool field, bool value, [CallerMemberName] string? name = null)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
