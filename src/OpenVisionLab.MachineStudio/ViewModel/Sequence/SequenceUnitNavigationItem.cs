using OpenVisionLab;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record SequenceUnitNavigationItem(string Key, string Name, string Id, string? UnitId, string? SequenceId, int StepCount, int DeviceCount = 0)
{
    public bool HasDeviceCount => UnitId is not null;
    public string DeviceCountText => DeviceCount.ToString(System.Globalization.CultureInfo.CurrentCulture);
    public string DeviceCountToolTip => string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.UnitPillDevices"), DeviceCount);
    public string ItemToolTip => UnitId is null ? Id : string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.UnitChipTipFormat"), Id, Name, DeviceCount);
    public string ScopeText => OpenVisionLanguageService.T(UnitId is null ? "Shell.Sequence" : "Properties.Unit");
    public string StepCountText => SequenceId is null ? OpenVisionLanguageService.T("Sequence.NoSequenceSelected") : string.Format(OpenVisionLanguageService.T("R24.StepCount"), StepCount);
    // 목록 항목의 접근성 이름은 항목의 ToString이다. record 기본값("SequenceUnitNavigationItem { Key = … }") 대신 화면의 유닛 이름을 돌려준다(역할 검증 2회차).
    public override string ToString() => Name;
}
