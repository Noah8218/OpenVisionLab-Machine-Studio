using OpenVisionLab.Machine.Simulation.Faults;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record SimulationFaultKindOption(SimulationFaultKind Kind, string Name);

public sealed record FaultForcedValueOption(bool Value, string Name);

public sealed record ActiveSimulationFaultItem(
    SimulationFaultKind Kind,
    string TargetId,
    string TargetName,
    string DisplayText,
    bool? ForcedValue,
    long ActivatedTick)
{
    public double? AnalogValue { get; init; }

    /// <summary>켠 조건 목록 둘째 줄의 화면 태그(채널 "CV-01.run" · 축 "AX-01" · 부품 태그). 태그가 없거나 DisplayText에 이미 있으면 빈 글. 대상 ID는 넣지 않는다.</summary>
    public string TargetTag { get; init; } = string.Empty;

    /// <summary>행 도움말 "원래 ID: …". 지원 · 진단용 원래 대상 키는 화면 글이 아니라 여기에만 둔다(사용자 지시 2026-12-03).</summary>
    public string? TargetIdTip => ScreenNames.IdTip(TargetId);
}

public enum FaultQuickMode
{
    Normal,
    AlwaysOn,
    AlwaysOff
}
