using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

// 촬영마다 생성하는 경로(이미지 세트 모듈)와의 창구.
public sealed partial class MainViewModel
{
    private IStudioCaptureGeneration? _captureGeneration;

    private void CreateCaptureGeneration() => _captureGeneration = MachineModules.Current.GetAll<IStudioCaptureGenerationContribution>().FirstOrDefault()
        ?.Create(new StudioCaptureGenerationContext(this));

    // 모듈이 없으면 생성 이미지를 줄 곳이 없다. 실행해서 시간 초과로 끝나게 두지 않고 시작 전에 막아 합성 이미지로 바꾸게 한다.
    internal Task<IReadOnlyList<RunCheckItem>> FindImageInputItemsAsync() =>
        _captureGeneration?.CheckAsync(CurrentProject, CurrentProjectPath, IsBuiltInJudgment) ?? Task.FromResult(FindUnavailableGenerators(CurrentProject));

    internal static IReadOnlyList<RunCheckItem> FindUnavailableGenerators(MachineProjectDocument project) =>
        project.Devices.Where(device => device.Kind == DeviceKind.Camera && device.Camera?.Generator is not null).Select(device =>
        {
            var component = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(part => part.BehaviorBindingId == device.Id);
            var target = component is null ? new RunCheckTarget(RunCheckTargetKind.Project, device.Id) : new RunCheckTarget(RunCheckTargetKind.Component, component.Id);
            return new RunCheckItem("ImageGeneration.Unavailable", ProjectDocumentDiagnosticSeverity.Error, [ScreenNames.DeviceName(project, device.Id)], target,
                [new RunCheckFix(RunCheckFixKind.OpenSettings, "UseSyntheticInput", [], target)], $"Camera {device.Id} needs a generated image for every capture.");
        }).ToArray();

    private sealed class StudioCaptureGenerationContext(MainViewModel main) : IStudioCaptureGenerationContext
    {
        public MachineProjectDocument CurrentProject => main.CurrentProject;
        public string? CurrentProjectPath => main.CurrentProjectPath;
        public SimulationSnapshot Snapshot => main._simulationSession.Engine.CurrentSnapshot;
        public Task<SimulationCommandResult> EnqueueAsync(SimulationCommand command) => main._simulationSession.Engine.EnqueueCommandAsync(command);
        public void Log(string message) => main._runtimeObservabilityJournal.Log("Vision", message);
        public StudioImageJudge Judge => ImageSetJudgmentPreparer.JudgeProjectImage;
    }
}
