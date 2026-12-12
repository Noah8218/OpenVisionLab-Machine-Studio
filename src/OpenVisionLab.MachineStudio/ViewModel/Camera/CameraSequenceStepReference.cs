namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record CameraSequenceStepReference(string ProjectId, string CameraId, string SequenceId, string StepId, string SequenceName, string StepName, int Order)
{
    public string Caption => $"{Order}. {StepName}";
    // 사용자 지시 2026-12-03: 스텝 · 시퀀스 ID를 쓰지 않는다. 스텝 번호 · 이름은 Caption에 있으므로 위치 줄은 시퀀스 이름만.
    public string LocationText => string.IsNullOrWhiteSpace(SequenceName) ? OpenVisionLab.OpenVisionLanguageService.T("ScreenName.UnnamedSequence") : SequenceName;
}
