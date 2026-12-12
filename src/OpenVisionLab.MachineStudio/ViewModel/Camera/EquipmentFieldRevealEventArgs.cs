namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 시안 v24 E17 · E18: 문제 목록 행 · 고치기 단추가 1. 장비 배치에서 장치를 고른 뒤 "이 칸을 보여 달라"고 뷰에 요청할 때 쓴다.
/// 받는 쪽(장비 속성 열)은 그 칸의 묶음을 펼치고 스크롤한 뒤 잠깐 강조한다. 값은 바꾸지 않는다.
/// </summary>
public sealed class EquipmentFieldRevealEventArgs(string deviceId, string fieldId) : EventArgs
{
    public string DeviceId { get; } = deviceId;

    /// <summary>장비 속성 칸 ID(예: inspArea · pitchX · resW · fovW).</summary>
    public string FieldId { get; } = fieldId;
}
