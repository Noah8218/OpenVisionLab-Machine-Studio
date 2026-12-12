using System.Windows;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.Machine.Simulation.Scenarios;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.MachineStudio.View.Inspector;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.View.Simulation;
using OpenVisionLab.MachineStudio.ViewModel;
using OpenVisionLab.MachineStudio.ViewModel.Simulation;

namespace OpenVisionLab.MachineStudio.Modules.Conditions;

/// <summary>조건 모듈. 없으면 설비 이상, 실행 조건, 실행 시험, 촬영 조건 화면과 메뉴가 없고 조건 없는 실행만 된다.</summary>
public sealed class ConditionsModule : IMachineModule
{
    public string Id => "openvisionlab.conditions";
    public string DisplayNameKey => "Module.Conditions.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<IConditionsShellModule>(new Shell());
        registry.Add<IShellViews>(new Views());
    }

    private sealed class Views : IShellViews
    {
        public FrameworkElement? CreateView(string slot) => slot switch
        {
            "simulation.conditions" => new SimulationExecutionConditionsView(),
            "simulation.experiment" => new ExperimentWorkspaceView(),
            "shell.faults" => new FaultSimulationPanelView(),
            "simulation.fault-list" => new SimulationFaultListView(),
            "inspector.faults" => new FaultCardView(),
            _ => null
        };
    }

    private sealed class Shell : IConditionsShellModule
    {
        public IFaultManager CreateFaults(Func<SimulationCommand, bool, Task<SimulationCommandResult>> dispatch, Func<MachineProjectDocument> project, Func<long> revision) =>
            new EquipmentFaultsViewModel(command => dispatch(command, command is InjectSimulationFaultCommand), project, revision);

        public IExecutionConditionsEditor CreateExecutionConditions(
            MachineLayoutViewModel layout,
            Func<MachineProjectDocument> project,
            Func<long> revision,
            Func<MachineProjectDocument, long, bool, (SimulationRuntimeConfiguration? Configuration, string Error)> compile,
            Func<bool> canEdit,
            StudioUiPreferenceStore preferences,
            Action applied) => new ExecutionConditionsEditorViewModel(layout, project, revision, compile, canEdit, preferences, applied);

        public bool HasFaults(SimulationSnapshot snapshot) => snapshot.GetFaults().Count != 0;

        public bool HasFaults(SimulationRunTerminal terminal) => terminal.GetFaults().Count != 0;

        public IReadOnlySet<string> GetFaultedDigitalInputs(SimulationSnapshot snapshot) =>
            snapshot.GetFaults().Where(fault => fault.Kind == SimulationFaultKind.StuckDigitalInput)
                .Select(fault => fault.TargetId).ToHashSet(StringComparer.Ordinal);

        public bool IsCylinderTravelBlocked(SimulationSnapshot snapshot, string componentId) =>
            snapshot.GetFaults().Any(fault => fault.Kind == SimulationFaultKind.CylinderTravelBlocked
                && string.Equals(fault.TargetId, componentId, StringComparison.Ordinal));

        public IEnumerable<(string Key, string Target, string State, string RecoveryKey)> GetFaultAlarms(SimulationSnapshot snapshot, MachineProjectDocument? project) =>
            FaultSnapshotPresentation.GetAlarms(snapshot, project);

        public string? GetEquipmentFaultState(SimulationSnapshot snapshot, LayoutItem item, MachineProjectDocument project) =>
            FaultSnapshotPresentation.GetEquipmentState(snapshot, item, project);

        public IConditionScenarioPresentation DescribeScenario(SimulationSnapshot? snapshot) =>
            new ConditionScenarioPresentation(snapshot?.GetConditionScenario() ?? DeterministicConditionScenarioSnapshot.NotConfigured);

        public IReadOnlyList<SimulationScenarioTargetOption> GetScheduledFaultTargets(SimulationSnapshot snapshot, SimulationWorkspaceViewModel workspace) =>
            new SimulationFaultTargetCatalog().GetTargets(snapshot, workspace.ScheduledFaultKind.ToEngineFaultKind())
                .Select(target => new SimulationScenarioTargetOption(target.Id, target.Name)).ToArray();

        public ICaptureConditions CreateCaptureConditions(Func<MachineProjectDocument> project, Func<bool> canEdit, Func<Action, bool> applyChange, Action definitionChanged) =>
            new CaptureConditionEditorViewModel(project, canEdit, applyChange, definitionChanged);

        public IRunTests CreateRunTests(MainViewModel main) => new SimulationRunTestsViewModel(() => main.CurrentProject, () => main.ExecutionConditions.Capture() as SimulationExecutionConditions,
            () => main.CanEditExecutionConditions, () => main.CanRunExecutionTest, () => main.MarkProjectChanged(),
            conditions => main.RunByQuantityAsync(SimulationRunQuantity.AsConfigured, timeLimit: null, recordTiming: false,
                conditionSource: ExecutionConditionSource.Record, recordedExecutionConditions: conditions));
    }
}
