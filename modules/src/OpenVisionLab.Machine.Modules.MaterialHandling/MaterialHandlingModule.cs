using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Modules.MaterialHandling.MaterialFlow;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Modules.MaterialHandling;

/// <summary>
/// 자재 흐름 모듈. 유한 공급 자리 · 버퍼 · 셔틀이 있는 유닛의 시퀀스 자동 생성을 생성기 확장 지점에, 특수 장비(검사 분류기 · 검사 인계 · 회전 테이블 · 로봇 · 픽 앤 플레이스) 실행을 장치 실행 확장 지점에 등록한다.
/// 모듈이 없으면(공개판) 그런 유닛도 배치 규칙에 따른 일반 생성으로 만든다.
/// </summary>
public sealed class MaterialHandlingModule : IMachineModule
{
    public string Id => "openvisionlab.materialhandling";
    public string DisplayNameKey => "Module.MaterialHandling.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<IUnitSequenceGenerationContributor>(new MaterialFlowContributor());
        registry.Add<IUnitSequenceGenerationContributor>(new EquipmentSequenceContributor());
        registry.Add<IDeviceRuntimeFactory>(new Devices.MaterialHandlingDevices());
        registry.Add<IMaterialFlowRuntimeProvider>(new AdvancedMaterialFlowFactory());
    }
}
