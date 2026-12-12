using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.Machine.Simulation.Camera;

namespace OpenVisionLab.Machine.Extensibility;

/// <summary>
/// 역할: 지금 프로세스가 쓰는 모듈 목록(<see cref="MachineModuleCatalog"/>)을 둔다. 의존성 주입 컨테이너가 없어 앱 · 엔진이 여기서 확장 지점을 찾는다.
/// 흐름: 앱은 시작 때 MainViewModel을 만들기 전에 한 번 <see cref="Use"/>를 부른다. 시험은 모듈을 직접 등록한 목록으로 부른다.
/// 엔진 안에서 부르는 자리(고칠 값 계산 · 자동 고치기)는 Simulation 쪽 자리에 함께 꽂는다. 엔진은 이 프로젝트를 참조하지 않기 때문이다.
/// 기본값은 빈 목록(공개판)이다.
/// </summary>
public static class MachineModules
{
    private static MachineModuleCatalog _current = new();

    public static MachineModuleCatalog Current => Volatile.Read(ref _current);

    public static void Use(MachineModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Volatile.Write(ref _current, catalog);
        CaptureFitCalculator.UseValues(catalog.Get<ICaptureFitValues>());
        RunCheckFixApplier.UseProvider(catalog.Get<IRunCheckFixProvider>());
        CameraPixelReader.Use(catalog.Get<ICameraPixelReader>());
        OpenVisionLab.Machine.Core.Projects.GeneratedImageSetRunInput.Use(catalog.Get<OpenVisionLab.Machine.Core.Projects.IGeneratedImageSetPolicy>());
        OpenVisionLab.Machine.Simulation.History.RunHistoryProviders.Use(catalog.Get<OpenVisionLab.Machine.Simulation.History.IRunHistoryProvider>());
        OpenVisionLab.Machine.Simulation.Engine.AcquisitionRuntime.Use(
            catalog.Get<OpenVisionLab.Machine.Simulation.Engine.IAcquisitionRuntimeProvider>(),
            catalog.Get<OpenVisionLab.Machine.Simulation.Engine.IExternalInspectionProvider>());
        OpenVisionLab.Machine.Sequence.Extensions.SequenceStepHandlers.WaitSignal = catalog.Get<OpenVisionLab.Machine.Sequence.Extensions.IWaitSignalExtension>();
        OpenVisionLab.Machine.Simulation.Workpieces.MaterialFlowRuntimeProviders.Use(catalog.Get<OpenVisionLab.Machine.Simulation.Workpieces.IMaterialFlowRuntimeProvider>());
        OpenVisionLab.Machine.Simulation.Scenarios.SimulationCommandTraceCodecs.Use(catalog.GetAll<OpenVisionLab.Machine.Simulation.Scenarios.ISimulationCommandTraceCodec>());
        OpenVisionLab.Machine.Sequence.Extensions.SequenceStepHandlers.Use(catalog.GetAll<OpenVisionLab.Machine.Sequence.Extensions.ISequenceStepHandler>());
        OpenVisionLab.Machine.Simulation.Engine.Features.SimulationFeatures.Use(catalog.GetAll<OpenVisionLab.Machine.Simulation.Engine.Features.ISimulationFeatureFactory>());
        OpenVisionLab.Machine.Simulation.Layout.DeviceRuntimes.Use(catalog.GetAll<OpenVisionLab.Machine.Simulation.Layout.IDeviceRuntimeFactory>());
        OpenVisionLab.Machine.Simulation.Engine.ExecutionConditionProviders.Use(catalog.Get<OpenVisionLab.Machine.Simulation.Engine.IExecutionConditionProvider>());
        OpenVisionLab.Machine.Sequence.Authoring.UnitSequenceGenerationContributors.Use(catalog.GetAll<OpenVisionLab.Machine.Sequence.Authoring.IUnitSequenceGenerationContributor>());
        OpenVisionLab.Machine.Simulation.Readiness.RunCheckSources.Use(catalog.GetAll<OpenVisionLab.Machine.Simulation.Readiness.IRunCheckSource>());
    }
}
