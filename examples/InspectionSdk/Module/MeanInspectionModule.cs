using OpenVisionLab.Machine.Extensibility;

namespace OpenVisionLab.Machine.Examples.MeanInspection;

public sealed class MeanInspectionModule : IMachineModule
{
    public string Id => "example.mean-inspection";
    public string DisplayNameKey => "Example.MeanInspection.Name";
    public string ModuleVersion => "1.0.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<IHeadlessCommand>(new InspectCommand(registry.ModuleFolder));
    }
}
