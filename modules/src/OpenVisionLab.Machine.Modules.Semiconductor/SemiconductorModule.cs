using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Modules.Semiconductor.Devices;
using OpenVisionLab.Machine.Simulation.Layout;

namespace OpenVisionLab.Machine.Modules.Semiconductor;

public sealed class SemiconductorModule : IMachineModule
{
    public string Id => "openvisionlab.semiconductor";
    public string DisplayNameKey => "Module.Semiconductor.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<IDeviceRuntimeFactory>(new SemiconductorDevices());
    }
}
