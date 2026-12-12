using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Modules.Safety.Interlock;
using OpenVisionLab.Machine.Sequence.Extensions;
using OpenVisionLab.Machine.Simulation.Engine.Features;

namespace OpenVisionLab.Machine.Modules.Safety;

/// <summary>
/// 작업자 안전 모듈. 가상 작업자 인터록(양손 버튼 · 라이트 커튼)을 시뮬레이션 기능 확장 지점에 등록한다.
/// 확장 입력의 편집과 컴파일을 함께 등록한다. 모듈이 없으면 코어는 원본 입력을 보존하고 실행을 거절한다.
/// </summary>
public sealed class SafetyModule : IMachineModule
{
    public string Id => "openvisionlab.safety";
    public string DisplayNameKey => "Module.Safety.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<IWaitSignalExtension>(new OperatorInputs());
        registry.Add<ISimulationFeatureFactory>(new OperatorInterlockFeatureFactory());
    }
}
