using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Modules.Conditions.Runtime;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Faults;
using OpenVisionLab.Machine.Simulation.Scenarios;

namespace OpenVisionLab.Machine.Modules.Conditions;

public sealed class ExecutionConditionsModule : IMachineModule
{
    public string Id => "openvisionlab.executionconditions";
    public string DisplayNameKey => "Module.ExecutionConditions.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<IExecutionConditionProvider>(new ExecutionConditionProvider());
        registry.Add<ISimulationCommandTraceCodec>(new ConditionsCommandTraceCodec());
        registry.Add<IExecutionConditionCatalog>(SimulationExecutionConditionCatalog.Instance);
    }
}
