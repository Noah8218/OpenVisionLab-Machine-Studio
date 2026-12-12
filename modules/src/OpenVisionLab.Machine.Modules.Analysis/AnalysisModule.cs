using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Modules.Analysis.History;
using OpenVisionLab.Machine.Modules.Analysis.Readiness;
using OpenVisionLab.Machine.Persistence.History;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.Machine.Sequence.Compilation;
using OpenVisionLab.Machine.Simulation.Analysis;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.Machine.Simulation.Snapshots;

namespace OpenVisionLab.Machine.Modules.Analysis;

public sealed class AnalysisModule : IMachineModule
{
    public string Id => "openvisionlab.analysis";
    public string DisplayNameKey => "Module.Analysis.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<IRunPairReportService>(new RunPairReportService());
        registry.Add<IRunRecordStoreFactory>(new RunRecordStoreFactory());
        registry.Add<ICaptureFitValues>(new CaptureFitValues());
        registry.Add<IRunCheckFixProvider>(new RunCheckFixes());
        registry.Add<IRunHistoryProvider>(new RunHistoryProvider());
        registry.Add<OpenVisionLab.Machine.Simulation.Sequences.IRecipeDryRun>(new DryRun.DeterministicRecipeDryRunRunner());
        registry.Add<OpenVisionLab.Machine.Simulation.Sequences.ISequenceStepPreview>(new DryRun.DeterministicSequenceStepPreviewRunner());
        registry.Add<ICaptureFitCheck>(new DryRun.CaptureFitCheck());
    }
}
