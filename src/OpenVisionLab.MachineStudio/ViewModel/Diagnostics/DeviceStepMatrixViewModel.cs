using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.History;
using System.Text.Json;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>"장치별 스텝 표"의 범위: 한 유닛 / 전체 라인(모든 스테이션의 모든 유닛) / 한 스테이션.</summary>
public enum DeviceStepMatrixScope
{
    Unit,
    AllLines,
    Station
}

internal sealed record DeviceStepMatrixTarget(string UnitId, string DeviceId);

/// <summary>하단 패널 "장치별 스텝 표"가 본체와 주고받는 것. 표를 만들고 보이는 일은 진단 모듈의 파생 형식이 한다.</summary>
public class DeviceStepMatrixViewModel : ViewModelBase
{
    private static readonly RelayCommand Unavailable = new(_ => { }, _ => false);

    /// <summary>칸의 번호 단추를 눌렀을 때 (유닛 Id, 스텝 번호 1부터)로 호출된다.</summary>
    public Action<string, int>? StepSelected { get; set; }
    public Action<MachineRunRecord, RunUnitEventRange>? UnitEventSelected { get; set; }
    /// <summary>신호 채널 ID의 현재 값 행.</summary>
    public Func<string, DigitalIoSignalItemViewModel?>? LiveSignal { get; set; }
    /// <summary>실행 기록 ID의 화면 번호.</summary>
    public Func<string, int?>? RunNumber { get; set; }
    public virtual ICommand ShowMatrixCommand => Unavailable;
    public virtual void Apply(MachineProjectDocument? project) { }
    public virtual void ApplyArchive(MachineRunRecord? record) { }
    public virtual void RefreshSignals() { }
    public virtual void SetScope(DeviceStepMatrixScope scope, string? scopeId) { }
    internal virtual void RevealDevice(DeviceStepMatrixTarget target) { }
}
